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
        var full = 0;
        var warned = false;
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var purge = scope.ServiceProvider.GetRequiredService<IPurgeConversationReceipts>();
                var deleted = await purge.RunBatchAsync(stoppingToken);
                full = deleted == IPurgeConversationReceipts.BatchSize ? full + 1 : 0;
                var age = await purge.OldestExpiredAgeAsync(stoppingToken);
                if (age.HasValue)
                {
                    logger.LogWarning("Còn khóa hội thoại hết hạn {AgeSeconds}s sau khi dọn {Count}, {FullBatches} lô đầy liên tiếp",
                        age.Value.TotalSeconds, deleted, full);
                }
                else if (warned || deleted > 0)
                {
                    logger.LogInformation("Không còn khóa hội thoại hết hạn, đã dọn {Count}, {FullBatches} lô đầy", deleted, full);
                }
                warned = age.HasValue;
                if (!warned) full = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Không dọn được khóa hội thoại, thử lại ở lượt sau"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
