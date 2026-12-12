namespace ChatSupport.HistoryWorker;

public sealed class WorkerOptions
{
    /// <summary>File được "chạm" định kỳ khi consumer đang kết nối; Docker healthcheck kiểm tra thời gian sửa đổi.</summary>
    public string HeartbeatFile { get; set; } = "/tmp/worker-alive";
}

/// <summary>Trạng thái chia sẻ giữa consumer và heartbeat.</summary>
public sealed class WorkerState
{
    private volatile bool _connected;
    public bool IsConnected { get => _connected; set => _connected = value; }
}
