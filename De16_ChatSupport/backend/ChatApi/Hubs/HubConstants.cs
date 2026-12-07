namespace ChatSupport.ChatApi.Hubs;

public static class GroupNames
{
    public const string Agents = "agents";

    /// <summary>Mỗi phiên chat ứng với đúng một SignalR Group.</summary>
    public static string Conversation(Guid id) => $"conversation:{id:N}";
}

/// <summary>Tên các sự kiện server → client.</summary>
public static class HubEvents
{
    public const string ReceiveMessage = "ReceiveMessage";
    public const string ConversationCreated = "ConversationCreated";
    public const string ConversationUpdated = "ConversationUpdated";
    public const string ConversationClosed = "ConversationClosed";
}
