namespace ServiceDesk.Modules.Identity.Application.Contracts;

public sealed record VerifyEmailRequest(string Email, string Code);
public sealed record ResendVerificationRequest(string Email);
public sealed record MfaCodeRequest(string Code);
public sealed record MfaDisableRequest(string CurrentPassword, string Code, bool UseRecoveryCode = false);
public sealed record MfaLoginRequest(string MfaChallengeToken, string Code, bool UseRecoveryCode = false);
public sealed record MfaSetupResponse(string Secret, string OtpAuthUri);
public sealed record RecoveryCodesResponse(string[] RecoveryCodes);
public sealed record SessionInfo(Guid SessionId, string? IpAddress, string? DeviceInfo, DateTime CreatedAt, DateTime LastUsedAt,
    DateTime ExpiresAt, bool IsCurrent);
public sealed record SessionRevokeResponse(int Revoked);
public sealed record SecurityAuditLogRow(Guid Id, string EventType, string? ActorUserId, string? TargetUserId,
    string Outcome, string? IpAddress, string? UserAgent, string? DetailCode, DateTime CreatedAt);
public sealed record SecurityAuditLogPage(SecurityAuditLogRow[] Items, int Page, int PageSize, int TotalCount);
public sealed record SecurityAuditQuery(int Page = 1, int PageSize = 50, string? EventType = null, string? UserId = null,
    string? Outcome = null, DateTime? From = null, DateTime? To = null);
