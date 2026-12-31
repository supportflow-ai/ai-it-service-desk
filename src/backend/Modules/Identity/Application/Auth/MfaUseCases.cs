using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Auth;

public interface ISetupMfa { Task<MfaSetupResponse?> ExecuteAsync(CancellationToken cancellationToken = default); }
public interface IEnableMfa { Task<IReadOnlyList<string>?> EnableAsync(string code, CancellationToken cancellationToken = default); }
public interface IDisableMfa { Task<IdentityOperationResult> ExecuteAsync(MfaDisableRequest request, CancellationToken cancellationToken = default); }
public interface IRegenerateMfaRecoveryCodes { Task<IReadOnlyList<string>?> RegenerateAsync(string code, CancellationToken cancellationToken = default); }
public interface ILoginWithMfa { Task<AuthResult> ExecuteAsync(MfaLoginRequest request, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default); }

internal sealed class MfaUseCases(IIdentitySecurityGateway gateway, ICurrentUser currentUser, IClock clock,
    IAccessTokenIssuer tokens) : ISetupMfa, IEnableMfa, IDisableMfa, IRegenerateMfaRecoveryCodes, ILoginWithMfa
{
    public Task<MfaSetupResponse?> ExecuteAsync(CancellationToken cancellationToken = default) =>
        gateway.SetupMfaAsync(UserId(), clock.UtcNow.UtcDateTime, cancellationToken);

    public Task<IReadOnlyList<string>?> EnableAsync(string code, CancellationToken cancellationToken = default) =>
        gateway.EnableMfaAsync(UserId(), code, clock.UtcNow.UtcDateTime, cancellationToken);

    public Task<IdentityOperationResult> ExecuteAsync(MfaDisableRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return gateway.DisableMfaAsync(UserId(), request.CurrentPassword, request.Code, request.UseRecoveryCode,
            clock.UtcNow.UtcDateTime, cancellationToken);
    }

    public Task<IReadOnlyList<string>?> RegenerateAsync(string code, CancellationToken cancellationToken = default) =>
        gateway.RegenerateMfaRecoveryCodesAsync(UserId(), code, clock.UtcNow.UtcDateTime, cancellationToken);

    public async Task<AuthResult> ExecuteAsync(MfaLoginRequest request, string? ipAddress, string? userAgent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await gateway.CompleteMfaLoginAsync(request.MfaChallengeToken, request.Code, request.UseRecoveryCode,
            clock.UtcNow.UtcDateTime, ipAddress, userAgent, cancellationToken);
        if (!result.Succeeded || result.User is null || result.RawRefreshToken is null)
            return AuthResult.Failed("InvalidMfaChallengeOrCode");
        var accessToken = result.SessionFamilyId is { } sid
            ? tokens.GenerateToken(result.User, sid)
            : tokens.GenerateToken(result.User);
        return AuthResult.Success(accessToken, result.User, result.RawRefreshToken) with
        {
            IsBrowserSession = result.IsBrowserSession
        };
    }

    private string UserId() => AuthenticatedActor.RequireId(currentUser).ToString();
}
