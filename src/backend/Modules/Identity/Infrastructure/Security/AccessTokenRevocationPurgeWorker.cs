using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal sealed class AccessTokenRevocationPurgeWorker(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<AccessTokenRevocationPurgeWorker> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                int deleted;
                do
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var store = scope.ServiceProvider.GetRequiredService<IAccessTokenRevocationStore>();
                    deleted = await store.PurgeExpiredAsync(clock.UtcNow.UtcDateTime, BatchSize, stoppingToken);
                } while (deleted == BatchSize && !stoppingToken.IsCancellationRequested);

                if (deleted > 0)
                    logger.LogInformation("Purged {Count} expired access-token revocations.", deleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not purge expired access-token revocations; retrying later.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
