using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal sealed class PostgresAccessTokenRevocationStore(DbContext context, IClock clock) : IAccessTokenRevocationStore
{
    public async Task RevokeAsync(string jti, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        if (jti.Length > 64) throw new ArgumentException("jti cannot exceed 64 characters.", nameof(jti));

        var expiresAt = AsUtc(expiresAtUtc);
        DateTime effectiveExpiry;
        try { effectiveExpiry = expiresAt.Add(AccessTokenRevocationPolicy.AccessTokenClockSkew); }
        catch (ArgumentOutOfRangeException) { effectiveExpiry = DateTime.MaxValue; }
        var now = clock.UtcNow.UtcDateTime;
        if (effectiveExpiry <= now) return;

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.revoked_access_tokens (jti, expires_at, revoked_at)
            VALUES ({jti}, {effectiveExpiry}, {now})
            ON CONFLICT (jti) DO NOTHING
            """, cancellationToken);
    }

    public Task<bool> IsRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        var now = clock.UtcNow.UtcDateTime;
        return context.Set<RevokedAccessToken>().AsNoTracking()
            .AnyAsync(token => token.Jti == jti && token.ExpiresAt > now, cancellationToken);
    }

    public Task<int> PurgeExpiredAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 10_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var now = AsUtc(nowUtc);
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH expired AS (
                SELECT jti
                FROM public.revoked_access_tokens
                WHERE expires_at <= {now}
                ORDER BY expires_at
                LIMIT {batchSize}
            )
            DELETE FROM public.revoked_access_tokens AS tokens
            USING expired
            WHERE tokens.jti = expired.jti
            """, cancellationToken);
    }

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Utc
        ? value
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
