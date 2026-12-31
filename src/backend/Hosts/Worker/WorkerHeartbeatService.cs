using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Worker;

public sealed class WorkerHeartbeatOptions
{
    public const string SectionName = "Worker";
    public const int DefaultIntervalSeconds = 30;

    /// <summary>Đường dẫn tệp heartbeat có thể ghi bởi non-root user; để trống sẽ dùng <c>/tmp/worker-heartbeat</c> trên Linux.</summary>
    public string HeartbeatPath { get; set; } = string.Empty;

    public int HeartbeatIntervalSeconds { get; set; } = DefaultIntervalSeconds;
}

/// <summary>
/// Ghi dấu thời gian UTC định kỳ theo timer độc lập, một cách nguyên tử, để Docker HEALTHCHECK kiểm tra
/// <b>liveness</b> của tiến trình và event loop của Worker.
/// Lưu ý hợp đồng: cơ chế này không truy vấn DB và không thay thế readiness hay giám sát tiến độ outbox/background job.
/// Nếu job nghiệp vụ bị kẹt trong khi timer này vẫn chạy, HEALTHCHECK vẫn xanh; cần theo dõi backlog và lỗi job qua log/metrics.
/// </summary>
public sealed class WorkerHeartbeatService(
    IOptions<WorkerHeartbeatOptions> options,
    ILogger<WorkerHeartbeatService> logger,
    IClock? clock = null) : BackgroundService
{
    private DateTimeOffset UtcNow => clock?.UtcNow ?? DateTimeOffset.UtcNow;

    public string HeartbeatPath => ResolvePath(options.Value.HeartbeatPath);

    public static string ResolvePath(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.Combine(Path.GetTempPath(), "worker-heartbeat");
        }

        return Path.GetFullPath(configuredPath.Trim());
    }

    public static void WriteHeartbeat(string path, DateTimeOffset timestampUtc)
    {
        var fullPath = ResolvePath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, timestampUtc.ToUniversalTime().ToString("O"));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Không che ngoại lệ ghi gốc bằng lỗi dọn tệp tạm.
            }

            throw;
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        TryWriteHeartbeat(HeartbeatPath);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = HeartbeatPath;
        var intervalSeconds = options.Value.HeartbeatIntervalSeconds > 0
            ? options.Value.HeartbeatIntervalSeconds
            : WorkerHeartbeatOptions.DefaultIntervalSeconds;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                TryWriteHeartbeat(path);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Worker heartbeat service đang dừng theo yêu cầu hủy.");
        }
    }

    private void TryWriteHeartbeat(string path)
    {
        try
        {
            WriteHeartbeat(path, UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Không ghi được worker heartbeat tại {HeartbeatPath}.", path);
        }
    }
}
