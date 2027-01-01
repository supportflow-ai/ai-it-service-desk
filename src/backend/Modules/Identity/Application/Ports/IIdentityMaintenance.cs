namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface IIdentityMaintenance
{
    Task<int> PurgeExpiredMfaChallengesAsync(DateTime now, CancellationToken cancellationToken = default);
    Task<int> PurgeExpiredEmailVerificationCodesAsync(DateTime now, CancellationToken cancellationToken = default);
}
