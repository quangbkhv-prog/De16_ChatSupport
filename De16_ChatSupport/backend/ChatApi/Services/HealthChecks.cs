using ChatSupport.Shared.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ChatSupport.ChatApi.Services;

public sealed class DatabaseHealthCheck(ChatDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            return await db.Database.CanConnectAsync(ct)
                ? HealthCheckResult.Healthy("PostgreSQL kết nối được")
                : HealthCheckResult.Unhealthy("Không kết nối được PostgreSQL");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Lỗi PostgreSQL", ex);
        }
    }
}

/// <summary>RabbitMQ mất kết nối chỉ ở mức Degraded: chat realtime vẫn chạy, sự kiện chờ trong Outbox.</summary>
public sealed class RabbitMqHealthCheck(OutboxPublisher publisher, ChatDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var pending = -1;
        try { pending = await db.OutboxEvents.CountAsync(o => o.PublishedAt == null, ct); }
        catch { /* DB lỗi đã được DatabaseHealthCheck báo */ }

        var data = new Dictionary<string, object> { ["pendingOutboxEvents"] = pending };
        return publisher.IsConnected
            ? HealthCheckResult.Healthy("RabbitMQ đã kết nối", data)
            : HealthCheckResult.Degraded("RabbitMQ chưa kết nối; sự kiện được giữ trong Outbox", data: data);
    }
}
