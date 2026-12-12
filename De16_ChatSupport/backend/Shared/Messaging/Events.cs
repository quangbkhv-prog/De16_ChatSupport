using System.Text.Json;

namespace ChatSupport.Shared.Messaging;

/// <summary>Sự kiện "tin nhắn đã gửi" (routing key: message.sent).</summary>
public sealed record MessageSentEvent(
    Guid MessageId,
    Guid ConversationId,
    Guid SenderId,
    string SenderName,
    string SenderRole,
    long Sequence,
    string Content,
    DateTime SentAt);

/// <summary>Sự kiện "phiên kết thúc" (routing key: conversation.closed).</summary>
public sealed record ConversationClosedEvent(
    Guid EventId,
    Guid ConversationId,
    Guid ClosedById,
    string ClosedByRole,
    DateTime ClosedAt,
    long LastSequence);

public static class EventSerializer
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8) => JsonSerializer.Deserialize<T>(utf8, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
