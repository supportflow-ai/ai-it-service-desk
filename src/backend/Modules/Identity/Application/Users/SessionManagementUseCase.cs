using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IManageSessions
{
    Task<IReadOnlyList<SessionInfo>> ListAsync(string? currentRefreshToken, CancellationToken cancellationToken = default,
        Guid? currentSessionFamilyId = null);
    Task<bool> RevokeAsync(Guid sessionId, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
    Task<int> RevokeOthersAsync(string? currentRefreshToken, string? ipAddress, string? userAgent,
        CancellationToken cancellationToken = default, Guid? currentSessionFamilyId = null);
}

internal sealed class SessionManagementUseCase(IRefreshTokenStore refreshTokens, ICurrentUser currentUser, IClock clock) : IManageSessions
{
    public async Task<IReadOnlyList<SessionInfo>> ListAsync(string? currentRefreshToken, CancellationToken cancellationToken = default,
        Guid? currentSessionFamilyId = null)
    {
        var userId = UserId();
        var now = clock.UtcNow.UtcDateTime;
        var currentFamily = await CurrentFamilyAsync(userId, currentRefreshToken, currentSessionFamilyId, now, cancellationToken);
        return await refreshTokens.GetActiveSessionsAsync(userId, currentFamily, now, cancellationToken);
    }

    public Task<bool> RevokeAsync(Guid sessionId, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default) =>
        refreshTokens.RevokeFamilyForUserAsync(UserId(), sessionId, clock.UtcNow.UtcDateTime, ipAddress, userAgent, cancellationToken);

    public async Task<int> RevokeOthersAsync(string? currentRefreshToken, string? ipAddress, string? userAgent,
        CancellationToken cancellationToken = default, Guid? currentSessionFamilyId = null)
    {
        var userId = UserId();
        var now = clock.UtcNow.UtcDateTime;
        var familyId = await CurrentFamilyAsync(userId, currentRefreshToken, currentSessionFamilyId, now, cancellationToken);
        return await refreshTokens.RevokeOtherSessionsAsync(userId, familyId, now, ipAddress, userAgent, cancellationToken);
    }

    private async Task<Guid?> CurrentFamilyAsync(string userId, string? rawToken, Guid? currentSessionFamilyId,
        DateTime now, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(rawToken))
        {
            var token = await refreshTokens.FindByHashAsync(TokenHasher.Hash(rawToken.Trim()), cancellationToken);
            if (token is not null && token.UserId == userId && token.RevokedAt is null && token.ExpiresAt > now)
                return token.FamilyId;
        }
        return currentSessionFamilyId;
    }

    private string UserId() => AuthenticatedActor.RequireId(currentUser).ToString();
}
