using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Ticketing.Application.Conversation;

namespace ServiceDesk.Worker;

public sealed class ReceiptCleanupWorker(IServiceScopeFactory scopes, ILogger<ReceiptCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var purge = scope.ServiceProvider.GetRequiredService<IPurgeConversationReceipts>();
                var deleted = await purge.RunBatchAsync(stoppingToken);
                if (deleted > 0) logger.LogInformation("Đã dọn {Count} khóa hội thoại hết hạn", deleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Không dọn được khóa hội thoại, thử lại ở lượt sau"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
