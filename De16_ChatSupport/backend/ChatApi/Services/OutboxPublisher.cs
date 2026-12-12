using System.Text;
using ChatSupport.Shared.Data;
using ChatSupport.Shared.Domain;
using ChatSupport.Shared.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace ChatSupport.ChatApi.Services;

/// <summary>
/// Đọc bảng Outbox theo thứ tự Id và phát vào RabbitMQ với publisher confirms.
/// RabbitMQ/Worker dừng chỉ làm sự kiện nằm chờ trong Outbox; luồng chat realtime không bị ảnh hưởng.
/// Cơ chế at-least-once: nếu chết giữa lúc publish và đánh dấu, sự kiện được gửi lại; Worker chống trùng.
/// </summary>
public sealed class OutboxPublisher(
    IServiceScopeFactory scopes,
    IOptions<RabbitMqOptions> options,
    OutboxSignal signal,
    ILogger<OutboxPublisher> log) : BackgroundService
{
    private IConnection? _connection;
    private IChannel? _channel;
    private volatile bool _connected;
    private DateTime _lastCleanup = DateTime.UtcNow;

    public bool IsConnected => _connected;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EnsureChannelAsync(stoppingToken);
                var published = await PublishPendingAsync(stoppingToken);
                failures = 0;

                if (published == 0)
                {
                    await CleanupIfDueAsync(stoppingToken);
                    await signal.WaitAsync(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                _connected = false;
                var delay = TimeSpan.FromSeconds(Math.Min(10, Math.Pow(2, Math.Min(failures, 4))));
                log.LogWarning(ex, "Outbox publisher lỗi (lần {Failures}); thử lại sau {Delay}s. Sự kiện vẫn nằm an toàn trong Outbox.",
                    failures, delay.TotalSeconds);
                await DisposeChannelAsync();
                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        await DisposeChannelAsync();
    }

    private async Task EnsureChannelAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true } && _connection is { IsOpen: true }) return;

        await DisposeChannelAsync();

        var factory = options.Value.CreateConnectionFactory();
        _connection = await factory.CreateConnectionAsync("chat-api-outbox", ct);
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);
        await RabbitMqTopology.DeclareAsync(_channel, ct);

        _connected = true;
        log.LogInformation("Đã kết nối RabbitMQ, exchange {Exchange} sẵn sàng", MessagingConstants.Exchange);
    }

    private async Task<int> PublishPendingAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();

        var batch = await db.OutboxEvents
            .Where(o => o.PublishedAt == null)
            .OrderBy(o => o.Id)
            .Take(100)
            .ToListAsync(ct);
        if (batch.Count == 0) return 0;

        var count = 0;
        foreach (var evt in batch)
        {
            try
            {
                await PublishOneAsync(evt, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                evt.Attempts++;
                evt.LastError = Truncate(ex.Message, 1000);
                await db.SaveChangesAsync(CancellationToken.None); // lưu các sự kiện đã gửi trước đó + số lần thử
                throw; // dừng ở sự kiện lỗi để giữ đúng thứ tự
            }

            evt.PublishedAt = DateTime.UtcNow;
            evt.Attempts++;
            evt.LastError = null;
            count++;
        }

        await db.SaveChangesAsync(ct);
        log.LogDebug("Đã phát {Count} sự kiện từ Outbox vào RabbitMQ", count);
        return count;
    }

    private async Task PublishOneAsync(OutboxEvent evt, CancellationToken ct)
    {
        var props = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = evt.EventId.ToString(),
            Type = evt.EventType,
            CorrelationId = evt.ConversationId.ToString()
        };

        await _channel!.BasicPublishAsync(
            MessagingConstants.Exchange,
            evt.EventType,
            mandatory: true,
            basicProperties: props,
            body: Encoding.UTF8.GetBytes(evt.Payload),
            cancellationToken: ct);
    }

    private async Task CleanupIfDueAsync(CancellationToken ct)
    {
        if (DateTime.UtcNow - _lastCleanup < TimeSpan.FromHours(1)) return;
        _lastCleanup = DateTime.UtcNow;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
        var cutoff = DateTime.UtcNow.AddDays(-7);

        // Chỉ xoá sự kiện đã phát và (với tin nhắn) đã được Worker lưu vào bảng Messages.
        var removed = await db.OutboxEvents
            .Where(o => o.PublishedAt != null && o.PublishedAt < cutoff
                        && (o.EventType != MessagingConstants.MessageSentKey || db.Messages.Any(m => m.Id == o.EventId)))
            .ExecuteDeleteAsync(ct);
        if (removed > 0) log.LogInformation("Đã dọn {Removed} sự kiện Outbox cũ", removed);
    }

    private async Task DisposeChannelAsync()
    {
        _connected = false;
        var channel = _channel;
        var connection = _connection;
        _channel = null;
        _connection = null;

        try { if (channel is not null) await channel.DisposeAsync(); } catch { /* bỏ qua */ }
        try { if (connection is not null) await connection.DisposeAsync(); } catch { /* bỏ qua */ }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
