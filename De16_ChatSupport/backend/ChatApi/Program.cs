using System.Text;
using System.Text.Json;
using ChatSupport.ChatApi;
using ChatSupport.ChatApi.Endpoints;
using ChatSupport.ChatApi.Hubs;
using ChatSupport.ChatApi.Options;
using ChatSupport.ChatApi.Services;
using ChatSupport.Shared.Data;
using ChatSupport.Shared.Messaging;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// ── Cấu hình (mọi giá trị phụ thuộc môi trường đều đọc từ appsettings/biến môi trường) ──
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
builder.Services.Configure<SeedOptions>(builder.Configuration.GetSection("Seed"));

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Default (biến môi trường ConnectionStrings__Default).");
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwt.Secret) || jwt.Secret.Length < 32)
    throw new InvalidOperationException("Jwt:Secret phải có tối thiểu 32 ký tự (biến môi trường Jwt__Secret).");

// ── Database ──
builder.Services.AddDbContext<ChatDbContext>(o => o
    .UseNpgsql(connectionString)
    // Migration viết tay có thể lệch snapshot nhỏ; không để cảnh báo này làm hỏng việc khởi động.
    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)));

// ── Xác thực JWT (cả REST lẫn SignalR) ──
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role"
        };
        o.Events = new JwtBearerEvents
        {
            // WebSocket không gửi được header Authorization, SignalR truyền token qua query string.
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    ctx.Token = token;
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Agent", p => p.RequireAuthenticatedUser().RequireRole(Actor.AgentRole));

// ── CORS (chỉ cần khi chạy frontend dev server khác origin) ──
var origins = (builder.Configuration["Cors:Origins"] ?? "http://localhost:3000,http://localhost:5173")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

// ── Dịch vụ ứng dụng ──
builder.Services.AddSignalR();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddScoped<ChatService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<OutboxSignal>();
builder.Services.AddSingleton<OutboxPublisher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxPublisher>());

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<RabbitMqHealthCheck>("rabbitmq", failureStatus: HealthStatus.Degraded);

var app = builder.Build();

// ── Xử lý lỗi thống nhất (RFC 7807 ProblemDetails) ──
app.UseExceptionHandler(errors => errors.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, title, code) = ex switch
    {
        ApiException api => (api.Status, api.Message, api.Code),
        BadHttpRequestException => (StatusCodes.Status400BadRequest, "Yêu cầu không hợp lệ (sai định dạng dữ liệu).", "bad_request"),
        _ => (StatusCodes.Status500InternalServerError, "Lỗi máy chủ nội bộ.", "server_error")
    };

    if (status >= 500)
        ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ExceptionHandler")
            .LogError(ex, "Lỗi không mong đợi khi xử lý {Method} {Path}", ctx.Request.Method, ctx.Request.Path);

    var problem = new ProblemDetails { Status = status, Title = title };
    problem.Extensions["code"] = code;
    ctx.Response.StatusCode = status;
    await ctx.Response.WriteAsJsonAsync(problem, (JsonSerializerOptions?)null, "application/problem+json");
}));
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

// ── Endpoint ──
app.MapAuthEndpoints();
app.MapConversationEndpoints();
app.MapHub<ChatHub>("/hubs/chat");

app.MapOpenApi();
app.MapGet("/swagger", () => Results.Content(SwaggerPage, "text/html; charset=utf-8")).ExcludeFromDescription();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (ctx, report) =>
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                data = e.Value.Data
            })
        });
    }
});

// Migration + seed chạy trước khi Kestrel nhận request, nên /health/ready chỉ OK khi schema đã sẵn sàng.
await DatabaseInitializer.InitializeAsync(app.Services, app.Logger);

app.Run();

partial class Program
{
    private const string SwaggerPage = """
        <!doctype html>
        <html lang="vi">
        <head>
          <meta charset="utf-8" />
          <title>Chat Support API</title>
          <link rel="stylesheet" href="https://cdn.jsdelivr.net/npm/swagger-ui-dist@5/swagger-ui.css" />
        </head>
        <body>
          <div id="swagger-ui"></div>
          <script src="https://cdn.jsdelivr.net/npm/swagger-ui-dist@5/swagger-ui-bundle.js"></script>
          <script>
            window.onload = () => SwaggerUIBundle({ url: '/openapi/v1.json', dom_id: '#swagger-ui' });
          </script>
        </body>
        </html>
        """;
}
