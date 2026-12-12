using ChatSupport.HistoryWorker;
using ChatSupport.Shared.Data;
using ChatSupport.Shared.Messaging;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Default (biến môi trường ConnectionStrings__Default).");

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
builder.Services.Configure<WorkerOptions>(builder.Configuration.GetSection("Worker"));
builder.Services.AddDbContextFactory<ChatDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddSingleton<WorkerState>();
builder.Services.AddSingleton<MessageStore>();
builder.Services.AddHostedService<HistoryConsumerService>();
builder.Services.AddHostedService<HeartbeatService>();

builder.Build().Run();
