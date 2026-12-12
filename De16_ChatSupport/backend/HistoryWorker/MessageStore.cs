using ChatSupport.Shared.Data;
using ChatSupport.Shared.Domain;
using ChatSupport.Shared.Messaging;
using Microsoft.EntityFrameworkCore;

namespace ChatSupport.HistoryWorker;

/// <summary>Báo cho consumer biết lỗi này là vĩnh viễn: thử lại cũng không thể thành công → chuyển vào DLQ.</summary>
public sealed class PoisonMessageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Báo cho consumer biết cần thử lại (điều kiện có thể tự hết, ví dụ sự kiện đến sai thứ tự).</summary>
public sealed class TransientProcessingException(string message) : Exception(message);

public enum SaveOutcome
{
    Inserted,
    Duplicate
}

public sealed class MessageStore(IDbContextFactory<ChatDbContext> dbFactory, ILogger<MessageStore> log)
{
    /// <summary>
    /// Lưu tin nhắn idempotent: INSERT ... ON CONFLICT (Id) DO NOTHING. Chỉ khi chèn thật mới tăng MessageCount,
    /// cả hai câu lệnh nằm trong một giao dịch nên số đếm luôn khớp với số dòng trong bảng Messages.
    /// </summary>
    public async Task<SaveOutcome> SaveMessageAsync(MessageSentEvent evt, CancellationToken ct)
    {
        Validate(evt);
        var sentAt = ConversationRules.AsUtc(evt.SentAt);
        var storedAt = DateTime.UtcNow;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id", "ConversationId", "SenderId", "Sequence", "Content", "SentAt", "StoredAt")
            VALUES ({evt.MessageId}, {evt.ConversationId}, {evt.SenderId}, {evt.Sequence}, {evt.Content.Trim()}, {sentAt}, {storedAt})
            ON CONFLICT ("Id") DO NOTHING
            """, ct);

        if (inserted == 0)
        {
            await tx.RollbackAsync(ct);
            log.LogInformation("Bỏ qua tin nhắn trùng {MessageId} (phiên {ConversationId})", evt.MessageId, evt.ConversationId);
            return SaveOutcome.Duplicate;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Conversations"
            SET "MessageCount" = "MessageCount" + 1,
                "LastMessageAt" = GREATEST(COALESCE("LastMessageAt", {sentAt}), {sentAt})
            WHERE "Id" = {evt.ConversationId}
            """, ct);

        await tx.CommitAsync(ct);
        return SaveOutcome.Inserted;
    }

    /// <summary>
    /// Xử lý sự kiện đóng phiên: xác nhận Worker đã lưu đủ tin nhắn (đếm so với LastSequence) rồi đánh dấu HistorySyncedAt.
    /// Nếu còn thiếu thì ném TransientProcessingException để thử lại sau.
    /// </summary>
    public async Task MarkConversationClosedAsync(ConversationClosedEvent evt, CancellationToken ct)
    {
        if (evt.ConversationId == Guid.Empty || evt.EventId == Guid.Empty)
            throw new PoisonMessageException("Sự kiện conversation.closed thiếu ConversationId/EventId.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var stored = await db.Messages.AsNoTracking().LongCountAsync(m => m.ConversationId == evt.ConversationId, ct);
        if (stored < evt.LastSequence)
            throw new TransientProcessingException(
                $"Phiên {evt.ConversationId} mới lưu {stored}/{evt.LastSequence} tin nhắn; chờ các tin còn lại.");

        var now = DateTime.UtcNow;
        var rows = await db.Conversations
            .Where(c => c.Id == evt.ConversationId && c.HistorySyncedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.HistorySyncedAt, (DateTime?)now), ct);

        log.LogInformation(rows > 0
                ? "Đã đồng bộ xong lịch sử phiên {ConversationId} ({Stored} tin nhắn)"
                : "Phiên {ConversationId} đã được đánh dấu đồng bộ trước đó ({Stored} tin nhắn)",
            evt.ConversationId, stored);
    }

    private static void Validate(MessageSentEvent evt)
    {
        if (evt.MessageId == Guid.Empty) throw new PoisonMessageException("Thiếu MessageId.");
        if (evt.ConversationId == Guid.Empty) throw new PoisonMessageException("Thiếu ConversationId.");
        if (evt.SenderId == Guid.Empty) throw new PoisonMessageException("Thiếu SenderId.");
        if (evt.Sequence <= 0) throw new PoisonMessageException("Sequence phải > 0.");
        if (evt.SentAt == default) throw new PoisonMessageException("Thiếu thời gian gửi.");

        var error = ConversationRules.ValidateMessageContent(evt.Content, out _);
        if (error is not null) throw new PoisonMessageException(error);
    }
}
