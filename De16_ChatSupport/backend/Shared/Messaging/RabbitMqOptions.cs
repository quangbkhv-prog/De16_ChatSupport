using RabbitMQ.Client;

namespace ChatSupport.Shared.Messaging;

public sealed class RabbitMqOptions
{
    /// <summary>Ví dụ: amqp://user:pass@rabbitmq:5672/ (đọc từ biến môi trường RabbitMq__Url).</summary>
    public string Url { get; set; } = string.Empty;
    public int MaxDeliveryAttempts { get; set; } = 5;
    public ushort Prefetch { get; set; } = 10;

    public ConnectionFactory CreateConnectionFactory()
    {
        if (string.IsNullOrWhiteSpace(Url))
            throw new InvalidOperationException("Thiếu cấu hình RabbitMq:Url (biến môi trường RabbitMq__Url).");

        return new ConnectionFactory
        {
            Uri = new Uri(Url),
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(30)
        };
    }
}
