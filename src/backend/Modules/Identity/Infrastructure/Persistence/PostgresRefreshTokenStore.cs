using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Auth;

namespace ServiceDesk.Modules.Identity.Infrastructure.Persistence;

using ServiceDesk.Modules.Identity.Infrastructure.Security;

/// <summary>
/// Kho refresh token trên PostgreSQL. Mọi thao tác ghi lấy <see cref="UserSessionLock"/> trước trong giao dịch của mình;
/// câu UPDATE thu hồi vì vậy luôn bắt đầu sau khi mọi token đang được tạo cho người dùng đã commit.
/// </summary>
internal sealed class PostgresRefreshTokenStore(DbContext context) : IRefreshTokenStore
{
    public Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        return context.Set<RefreshToken>().AsNoTracking()
            .FirstOrDefaultAsync(r => r.TokenHash == tokenHash, cancellationToken);
    }

    public async Task<bool> TryRotateAsync(Guid currentTokenId, RefreshToken replacement, DateTime now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, replacement.UserId, cancellationToken);
        // UPDATE có điều kiện: chỉ một request thắng khi nhiều request dùng cùng token.
        var revoked = await context.Set<RefreshToken>()
            .Where(r => r.Id == currentTokenId && r.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAt, now), cancellationToken);
        if (revoked != 1)
        {
            return false;
        }

        context.Set<RefreshToken>().Add(replacement);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task RevokeFamilyAsync(string userId, Guid familyId, DateTime revokedAt, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        await RevokeFamilyInTransactionAsync(familyId, revokedAt, cancellationToken);
        var nextSecurityStamp = Guid.NewGuid().ToString("N");
        await context.Set<IdentityUser>()
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.SecurityStamp, nextSecurityStamp), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task RevokeSessionByTokenAsync(string tokenHash, DateTime revokedAt, CancellationToken cancellationToken = default)
    {
        var token = await FindByHashAsync(tokenHash, cancellationToken);
        if (token is null)
        {
            return;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, token.UserId, cancellationToken);
        await RevokeFamilyInTransactionAsync(token.FamilyId, revokedAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SessionInfo>> GetActiveSessionsAsync(string userId, Guid? currentFamilyId, DateTime now,
        CancellationToken cancellationToken = default)
    {
        var active = await context.Set<RefreshToken>().AsNoTracking()
            .Where(token => token.UserId == userId && token.RevokedAt == null && token.ExpiresAt > now)
            .OrderBy(token => token.CreatedAt).ToArrayAsync(cancellationToken);
        var sessionCreatedAt = await context.Set<RefreshToken>().AsNoTracking().Where(token => token.UserId == userId)
            .GroupBy(token => token.FamilyId)
            .Select(group => new { FamilyId = group.Key, CreatedAt = group.Min(token => token.CreatedAt) })
            .ToDictionaryAsync(value => value.FamilyId, value => value.CreatedAt, cancellationToken);
        return active.GroupBy(token => token.FamilyId).Select(group =>
        {
            var latest = group.MaxBy(token => token.CreatedAt)!;
            return new SessionInfo(group.Key, latest.IpAddress, latest.DeviceInfo, sessionCreatedAt[group.Key],
                latest.CreatedAt, group.Max(token => token.ExpiresAt), group.Key == currentFamilyId);
        }).OrderByDescending(session => session.LastUsedAt).ToArray();
    }

    public async Task<bool> RevokeFamilyForUserAsync(string userId, Guid familyId, DateTime revokedAt, string? ipAddress,
        string? userAgent, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var revoked = await context.Set<RefreshToken>()
            .Where(token => token.UserId == userId && token.FamilyId == familyId && token.RevokedAt == null && token.ExpiresAt > revokedAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt), cancellationToken);
        if (revoked == 0) return false;
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("SessionRevoked", userId, userId, "Success",
            RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), null, revokedAt));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> RevokeOtherSessionsAsync(string userId, Guid? currentFamilyId, DateTime revokedAt, string? ipAddress,
        string? userAgent, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var query = context.Set<RefreshToken>().Where(token => token.UserId == userId && token.RevokedAt == null && token.ExpiresAt > revokedAt);
        if (currentFamilyId is { } familyId) query = query.Where(token => token.FamilyId != familyId);
        var revoked = await query.ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt), cancellationToken);
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("OtherSessionsRevoked", userId, userId, "Success",
            RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), revoked.ToString(System.Globalization.CultureInfo.InvariantCulture), revokedAt));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return revoked;
    }

    private Task<int> RevokeFamilyInTransactionAsync(Guid familyId, DateTime revokedAt, CancellationToken cancellationToken) =>
        context.Set<RefreshToken>()
            .Where(r => r.FamilyId == familyId && r.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAt, revokedAt), cancellationToken);
}
