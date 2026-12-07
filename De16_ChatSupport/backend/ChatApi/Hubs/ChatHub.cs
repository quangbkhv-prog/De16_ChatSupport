using ChatSupport.ChatApi.Models;
using ChatSupport.ChatApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace ChatSupport.ChatApi.Hubs;

/// <summary>
/// SignalR Hub. Nhân viên tự động vào group "agents" (nhận thông báo phiên mới). Mỗi phiên là một group riêng;
/// chỉ người tham gia hợp lệ (đã qua kiểm tra quyền) mới được thêm vào group.
/// </summary>
[Authorize]
public sealed class ChatHub(ChatService chat, ILogger<ChatHub> log) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var actor = Actor.From(Context.User!);
        if (actor.IsAgent)
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupNames.Agents);

        log.LogInformation("SignalR kết nối {ConnectionId} ({Role}: {Name})", Context.ConnectionId, actor.Role, actor.Name);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (exception is null)
            log.LogInformation("SignalR ngắt kết nối {ConnectionId}", Context.ConnectionId);
        else
            log.LogWarning(exception, "SignalR kết nối {ConnectionId} bị ngắt bất thường", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>Tham gia group của phiên. Trả về thông tin phiên hiện tại.</summary>
    public async Task<ConversationDto> JoinConversation(Guid conversationId)
    {
        return await Run(async () =>
        {
            var actor = Actor.From(Context.User!);
            var dto = await chat.AuthorizeJoinAsync(actor, conversationId, Context.ConnectionAborted);
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupNames.Conversation(conversationId));
            log.LogInformation("{Role} {Name} vào group phiên {ConversationId}", actor.Role, actor.Name, conversationId);
            return dto;
        });
    }

    /// <summary>Rời group của phiên.</summary>
    public async Task LeaveConversation(Guid conversationId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupNames.Conversation(conversationId));
        log.LogInformation("Kết nối {ConnectionId} rời group phiên {ConversationId}", Context.ConnectionId, conversationId);
    }

    /// <summary>Gửi tin nhắn. clientMessageId giúp gửi lại an toàn (idempotent).</summary>
    public async Task<MessageDto> SendMessage(Guid conversationId, string content, Guid? clientMessageId)
    {
        return await Run(async () =>
        {
            var actor = Actor.From(Context.User!);
            var result = await chat.SendMessageAsync(actor, conversationId, content, clientMessageId, Context.ConnectionAborted);
            return result.Message;
        });
    }

    private static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (ApiException ex)
        {
            // HubException là loại duy nhất mà SignalR gửi nguyên thông điệp về client.
            throw new HubException(ex.Message);
        }
    }
}
