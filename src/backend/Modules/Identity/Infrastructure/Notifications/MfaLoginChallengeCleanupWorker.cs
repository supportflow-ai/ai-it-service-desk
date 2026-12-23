using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Notifications;

internal sealed class MfaLoginChallengeCleanupWorker(IServiceScopeFactory scopes, IClock clock,
    ILogger<MfaLoginChallengeCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var maintenance = scope.ServiceProvider.GetRequiredService<IIdentityMaintenance>();
                var deleted = await maintenance.PurgeExpiredMfaChallengesAsync(clock.UtcNow.UtcDateTime, stoppingToken);
                if (deleted > 0) logger.LogInformation("Đã dọn {Count} MFA login challenges hết hạn.", deleted);
                var expiredCodes = await maintenance.PurgeExpiredEmailVerificationCodesAsync(clock.UtcNow.UtcDateTime, stoppingToken);
                if (expiredCodes > 0) logger.LogInformation("Đã dọn {Count} mã xác thực email hết hạn.", expiredCodes);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Không dọn được MFA login challenges hết hạn."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
