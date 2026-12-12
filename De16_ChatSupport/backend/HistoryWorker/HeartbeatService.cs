using Microsoft.Extensions.Options;

namespace ChatSupport.HistoryWorker;

/// <summary>Worker không có cổng HTTP, nên báo "còn sống" bằng cách cập nhật một file khi consumer đang kết nối RabbitMQ.</summary>
public sealed class HeartbeatService(WorkerState state, IOptions<WorkerOptions> options, ILogger<HeartbeatService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = options.Value.HeartbeatFile;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (state.IsConnected)
                    await File.WriteAllTextAsync(path, DateTime.UtcNow.ToString("O"), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Không ghi được heartbeat file {Path}", path);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
