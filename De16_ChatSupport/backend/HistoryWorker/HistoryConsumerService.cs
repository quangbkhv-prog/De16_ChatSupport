using System.Collections.Concurrent;
using System.Text.Json;
using ChatSupport.Shared.Messaging;
using Microsoft.Extensions.Options;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ChatSupport.HistoryWorker;

/// <summary>
/// Consumer của history.queue. ACK thủ công sau khi đã ghi PostgreSQL thành công (không mất tin);
/// lỗi tạm thời → NACK requeue có trễ, tối đa N lần; lỗi vĩnh viễn → NACK không requeue (vào DLQ).
/// </summary>
public sealed class HistoryConsumerService(
    MessageStore store,
    WorkerState state,
    IOptions<RabbitMqOptions> options,
    ILogger<HistoryConsumerService> log) : BackgroundService
{
    private readonly ConcurrentDictionary<string, int> _attempts = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                state.IsConnected = false;
                failures++;
                var delay = TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, Math.Min(failures, 4))));
                log.LogWarning(ex, "Chưa kết nối được RabbitMQ (lần {Failures}); thử lại sau {Delay}s", failures, delay.TotalSeconds);
                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        state.IsConnected = false;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var opts = options.Value;
        var factory = opts.CreateConnectionFactory();

        await using var connection = await factory.CreateConnectionAsync("history-worker", ct);
        connection.ConnectionShutdownAsync += (_, args) =>
        {
            state.IsConnected = false;
            log.LogWarning("Mất kết nối RabbitMQ: {Reason}", args.ReplyText);
            return Task.CompletedTask;
        };
        connection.RecoverySucceededAsync += (_, _) =>
        {
            state.IsConnected = true;
            log.LogInformation("Đã khôi phục kết nối RabbitMQ, tiếp tục nhận message");
            return Task.CompletedTask;
        };

        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await RabbitMqTopology.DeclareAsync(channel, ct);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: opts.Prefetch, global: false, cancellationToken: ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, ea) => HandleAsync(channel, ea, opts.MaxDeliveryAttempts, ct);
        await channel.BasicConsumeAsync(MessagingConstants.HistoryQueue, autoAck: false, consumer: consumer, cancellationToken: ct);

        state.IsConnected = true;
        log.LogInformation("History Worker đang lắng nghe queue {Queue}", MessagingConstants.HistoryQueue);

        var closedTicks = 0;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            if (connection.IsOpen) { closedTicks = 0; continue; }

            // Đang chờ auto-recovery; nếu quá ~2 phút không hồi phục thì dựng lại toàn bộ kết nối.
            if (++closedTicks > 24) throw new InvalidOperationException("Kết nối RabbitMQ không hồi phục được.");
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs ea, int maxAttempts, CancellationToken ct)
    {
        var messageKey = ea.BasicProperties.MessageId ?? $"{ea.RoutingKey}:{ea.DeliveryTag}";
        try
        {
            switch (ea.RoutingKey)
            {
                case MessagingConstants.MessageSentKey:
                {
                    var evt = EventSerializer.Deserialize<MessageSentEvent>(ea.Body.Span)
                              ?? throw new PoisonMessageException("Payload message.sent rỗng.");
                    var outcome = await store.SaveMessageAsync(evt, ct);
                    log.LogInformation("Đã {Outcome} tin nhắn {MessageId} #{Sequence} của phiên {ConversationId}",
                        outcome == SaveOutcome.Inserted ? "lưu" : "bỏ qua (trùng)", evt.MessageId, evt.Sequence, evt.ConversationId);
                    break;
                }
                case MessagingConstants.ConversationClosedKey:
                {
                    var evt = EventSerializer.Deserialize<ConversationClosedEvent>(ea.Body.Span)
                              ?? throw new PoisonMessageException("Payload conversation.closed rỗng.");
                    await store.MarkConversationClosedAsync(evt, ct);
                    break;
                }
                default:
                    throw new PoisonMessageException($"Routing key không được hỗ trợ: {ea.RoutingKey}");
            }

            await AckAsync(channel, ea, ct);
            _attempts.TryRemove(messageKey, out _);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Đang tắt: không ACK → RabbitMQ giao lại cho lần chạy sau.
        }
        catch (Exception ex) when (IsPoison(ex))
        {
            log.LogError(ex, "Message {MessageKey} không hợp lệ/không thể xử lý, chuyển vào DLQ", messageKey);
            _attempts.TryRemove(messageKey, out _);
            await NackAsync(channel, ea, requeue: false, ct);
        }
        catch (Exception ex)
        {
            var attempt = _attempts.AddOrUpdate(messageKey, 1, (_, n) => n + 1);
            if (attempt >= maxAttempts)
            {
                log.LogError(ex, "Message {MessageKey} lỗi {Attempt}/{Max} lần, chuyển vào DLQ", messageKey, attempt, maxAttempts);
                _attempts.TryRemove(messageKey, out _);
                await NackAsync(channel, ea, requeue: false, ct);
                return;
            }

            var delay = TimeSpan.FromSeconds(Math.Min(10, Math.Pow(2, attempt)));
            log.LogWarning(ex, "Xử lý message {MessageKey} lỗi tạm thời (lần {Attempt}/{Max}); thử lại sau {Delay}s",
                messageKey, attempt, maxAttempts, delay.TotalSeconds);
            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { return; }

            // Dừng cả consumer trong lúc chờ nên các message sau không vượt mặt message đang lỗi → giữ thứ tự.
            await NackAsync(channel, ea, requeue: true, ct);
        }
    }

    private static bool IsPoison(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is PoisonMessageException or JsonException) return true;
            // Vi phạm ràng buộc toàn vẹn (SQLSTATE 23xxx) như FK/unique: thử lại cũng vô ích.
            if (e is PostgresException { SqlState: { } s } && s.StartsWith("23", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private async Task AckAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        try { await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Channel đã đóng giữa chừng: message sẽ được giao lại; ON CONFLICT DO NOTHING đảm bảo không lưu trùng.
            log.LogWarning(ex, "Không ACK được delivery {Tag}; message sẽ được giao lại", ea.DeliveryTag);
        }
    }

    private async Task NackAsync(IChannel channel, BasicDeliverEventArgs ea, bool requeue, CancellationToken ct)
    {
        try { await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: requeue, cancellationToken: ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Không NACK được delivery {Tag}", ea.DeliveryTag);
        }
    }
}
