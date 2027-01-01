using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Worker;

public sealed class WorkerHeartbeatOptions
{
    public const string SectionName = "Worker";
    public const int DefaultIntervalSeconds = 30;

    /// <summary>Đường dẫn tuyệt đối tới tệp heartbeat; null hoặc rỗng dùng thư mục tạm của hệ thống, còn chuỗi chỉ có khoảng trắng không hợp lệ.</summary>
    public string? HeartbeatPath { get; set; } = Path.Combine(Path.GetTempPath(), "worker-heartbeat");

    public int HeartbeatIntervalSeconds { get; set; } = DefaultIntervalSeconds;

    public static bool IsValid(WorkerHeartbeatOptions options)
    {
        if (options.HeartbeatIntervalSeconds is < 1 or > 60) return false;
        if (options.HeartbeatPath is { Length: > 0 } configuredPath &&
            (string.IsNullOrWhiteSpace(configuredPath) || configuredPath != configuredPath.Trim())) return false;

        var path = string.IsNullOrEmpty(options.HeartbeatPath)
            ? Path.Combine(Path.GetTempPath(), "worker-heartbeat")
            : options.HeartbeatPath;
        if (path.Contains('\0') || path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
            return false;

        if (!Path.IsPathFullyQualified(path)) return false;
        if (path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Contains("..", StringComparer.Ordinal)) return false;
        var trimmedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(trimmedPath, Path.GetPathRoot(trimmedPath), StringComparison.OrdinalIgnoreCase)) return false;
        if (Directory.Exists(trimmedPath)) return false;

        var root = Path.GetPathRoot(trimmedPath)!;
        var current = trimmedPath;
        while (!string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            if (new DirectoryInfo(current).LinkTarget is not null || new FileInfo(current).LinkTarget is not null ||
                (current != trimmedPath && File.Exists(current)))
                return false;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)) break;
            current = parent;
        }

        return true;
    }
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
        var path = string.IsNullOrEmpty(configuredPath) ? Path.Combine(Path.GetTempPath(), "worker-heartbeat") : configuredPath;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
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
        var path = HeartbeatPath;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Không xóa được worker heartbeat cũ tại {HeartbeatPath} khi khởi động.", path);
        }

        TryWriteHeartbeat(path);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = HeartbeatPath;
        var intervalSeconds = options.Value.HeartbeatIntervalSeconds;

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
