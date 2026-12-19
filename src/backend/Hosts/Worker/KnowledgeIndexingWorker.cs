using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;

namespace ServiceDesk.Worker;

/// <summary>
/// Worker nền đồng bộ chỉ mục vector Knowledge Base sang PostgreSQL/pgvector qua ai-service.
/// Tự bỏ qua lượt quét khi <c>KnowledgeIndex</c>/<c>Ai</c> chưa được bật.
/// </summary>
public sealed class KnowledgeIndexingWorker(
    IServiceScopeFactory scopes,
    ILogger<KnowledgeIndexingWorker> logger,
    TimeSpan? period = null) : BackgroundService
{
    private readonly TimeSpan _period = period ?? TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_period);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var client = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexClient>();
                    if (!client.IsEnabled) continue;

                    var processor = scope.ServiceProvider.GetRequiredService<IProcessKnowledgeIndexJobs>();
                    var result = await processor.RunBatchAsync(maxJobs: 10, stoppingToken);
                    if (result.SucceededCount > 0 || result.SupersededCount > 0 || result.FailedCount > 0)
                    {
                        logger.LogInformation(
                            "Knowledge index sweep: enqueued {Enqueued}, succeeded {Succeeded}, superseded {Superseded}, failed {Failed}.",
                            result.EnqueuedCount, result.SucceededCount, result.SupersededCount, result.FailedCount);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Knowledge index sweep failed ({FailureType}).", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
