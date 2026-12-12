using RabbitMQ.Client;

namespace ChatSupport.Shared.Messaging;

/// <summary>
/// Khai báo topology RabbitMQ (idempotent). Cả Chat API và History Worker cùng gọi,
/// nên thứ tự khởi động của hai service không quan trọng.
/// </summary>
public static class RabbitMqTopology
{
    public static async Task DeclareAsync(IChannel channel, CancellationToken ct = default)
    {
        await channel.ExchangeDeclareAsync(MessagingConstants.Exchange, ExchangeType.Topic,
            durable: true, autoDelete: false, arguments: null, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(MessagingConstants.DeadLetterExchange, ExchangeType.Direct,
            durable: true, autoDelete: false, arguments: null, cancellationToken: ct);

        await channel.QueueDeclareAsync(MessagingConstants.HistoryDeadLetterQueue,
            durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: ct);
        await channel.QueueBindAsync(MessagingConstants.HistoryDeadLetterQueue,
            MessagingConstants.DeadLetterExchange, MessagingConstants.DeadLetterRoutingKey,
            arguments: null, cancellationToken: ct);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = MessagingConstants.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = MessagingConstants.DeadLetterRoutingKey
        };
        await channel.QueueDeclareAsync(MessagingConstants.HistoryQueue,
            durable: true, exclusive: false, autoDelete: false, arguments: queueArgs, cancellationToken: ct);
        await channel.QueueBindAsync(MessagingConstants.HistoryQueue,
            MessagingConstants.Exchange, MessagingConstants.MessageSentKey,
            arguments: null, cancellationToken: ct);
        await channel.QueueBindAsync(MessagingConstants.HistoryQueue,
            MessagingConstants.Exchange, MessagingConstants.ConversationClosedKey,
            arguments: null, cancellationToken: ct);
    }
}
