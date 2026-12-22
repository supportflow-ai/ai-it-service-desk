namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface IAccessTokenRevocationStore
{
    Task RevokeAsync(string jti, DateTime expiresAtUtc, CancellationToken cancellationToken = default);
    Task<bool> IsRevokedAsync(string jti, CancellationToken cancellationToken = default);
    Task<int> PurgeExpiredAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default);
}
