namespace ChatSupport.ChatApi.Services;

/// <summary>Đánh thức OutboxPublisher ngay khi có sự kiện mới (thay vì chờ chu kỳ quét).</summary>
public sealed class OutboxSignal
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Notify()
    {
        try { _semaphore.Release(); }
        catch (SemaphoreFullException) { /* đã có tín hiệu đang chờ */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _semaphore.WaitAsync(timeout, ct);
}
