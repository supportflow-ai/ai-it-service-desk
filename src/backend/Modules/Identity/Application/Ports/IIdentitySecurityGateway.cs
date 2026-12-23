using ServiceDesk.Modules.Identity.Application.Contracts;

namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface IIdentitySecurityGateway
{
    Task<MfaSetupResponse?> SetupMfaAsync(string userId, DateTime now, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>?> EnableMfaAsync(string userId, string code, DateTime now, CancellationToken cancellationToken);
    Task<IdentityOperationResult> DisableMfaAsync(string userId, string currentPassword, string code, bool useRecoveryCode,
        DateTime now, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>?> RegenerateMfaRecoveryCodesAsync(string userId, string code, DateTime now,
        CancellationToken cancellationToken);
    Task<MfaLoginVerification> CompleteMfaLoginAsync(string challengeToken, string code, bool useRecoveryCode, DateTime now,
        string? ipAddress, string? userAgent, CancellationToken cancellationToken);
}
