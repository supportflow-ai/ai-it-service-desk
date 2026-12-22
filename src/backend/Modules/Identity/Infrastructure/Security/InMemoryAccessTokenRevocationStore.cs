using Microsoft.Extensions.Caching.Memory;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal static class AccessTokenRevocationPolicy
{
    internal static readonly TimeSpan AccessTokenClockSkew = TimeSpan.FromSeconds(30);
}

internal sealed class InMemoryAccessTokenRevocationStore(IMemoryCache cache) : IAccessTokenRevocationStore
{
    private const string KeyPrefix = "identity:revoked-access-token:";

    public Task RevokeAsync(string jti, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        if (expiresAtUtc.Kind != DateTimeKind.Utc)
            expiresAtUtc = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
        DateTime effectiveExpiry;
        try { effectiveExpiry = expiresAtUtc.Add(AccessTokenRevocationPolicy.AccessTokenClockSkew); }
        catch (ArgumentOutOfRangeException) { effectiveExpiry = DateTime.MaxValue; }
        if (effectiveExpiry > DateTime.UtcNow)
        {
            cache.Set(KeyPrefix + jti, true, new MemoryCacheEntryOptions
            {
                AbsoluteExpiration = new DateTimeOffset(effectiveExpiry)
            });
        }
        return Task.CompletedTask;
    }

    public Task<bool> IsRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        return Task.FromResult(cache.TryGetValue(KeyPrefix + jti, out _));
    }

    public Task<int> PurgeExpiredAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(0);
    }
}
