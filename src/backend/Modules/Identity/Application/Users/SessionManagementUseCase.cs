using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IManageSessions
{
    Task<IReadOnlyList<SessionInfo>> ListAsync(string? currentRefreshToken, CancellationToken cancellationToken = default);
    Task<bool> RevokeAsync(Guid sessionId, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
    Task<int> RevokeOthersAsync(string? currentRefreshToken, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
}

internal sealed class SessionManagementUseCase(IRefreshTokenStore refreshTokens, ICurrentUser currentUser, IClock clock) : IManageSessions
{
    public async Task<IReadOnlyList<SessionInfo>> ListAsync(string? currentRefreshToken, CancellationToken cancellationToken = default)
    {
        var userId = UserId();
        var currentFamily = await CurrentFamilyAsync(userId, currentRefreshToken, cancellationToken);
        return await refreshTokens.GetActiveSessionsAsync(userId, currentFamily, clock.UtcNow.UtcDateTime, cancellationToken);
    }

    public Task<bool> RevokeAsync(Guid sessionId, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default) =>
        refreshTokens.RevokeFamilyForUserAsync(UserId(), sessionId, clock.UtcNow.UtcDateTime, ipAddress, userAgent, cancellationToken);

    public async Task<int> RevokeOthersAsync(string? currentRefreshToken, string? ipAddress, string? userAgent,
        CancellationToken cancellationToken = default)
    {
        var userId = UserId();
        var familyId = await CurrentFamilyAsync(userId, currentRefreshToken, cancellationToken);
        return await refreshTokens.RevokeOtherSessionsAsync(userId, familyId, clock.UtcNow.UtcDateTime, ipAddress, userAgent, cancellationToken);
    }

    private async Task<Guid?> CurrentFamilyAsync(string userId, string? rawToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var token = await refreshTokens.FindByHashAsync(TokenHasher.Hash(rawToken.Trim()), cancellationToken);
        return token?.UserId == userId ? token.FamilyId : null;
    }

    private string UserId() => AuthenticatedActor.RequireId(currentUser).ToString();
}
