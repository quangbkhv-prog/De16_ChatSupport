namespace ChatSupport.Shared.Messaging;

public static class MessagingConstants
{
    public const string Exchange = "chat.events";
    public const string DeadLetterExchange = "chat.events.dlx";
    public const string HistoryQueue = "history.queue";
    public const string HistoryDeadLetterQueue = "history.queue.dlq";
    public const string DeadLetterRoutingKey = "history.dead";

    public const string MessageSentKey = "message.sent";
    public const string ConversationClosedKey = "conversation.closed";
}
