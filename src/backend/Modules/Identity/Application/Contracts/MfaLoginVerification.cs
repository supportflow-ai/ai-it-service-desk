namespace ServiceDesk.Modules.Identity.Application.Contracts;

public sealed record MfaLoginVerification(bool Succeeded, UserInfo? User = null, string? RawRefreshToken = null,
    bool IsBrowserSession = false, bool UsedRecoveryCode = false, Guid? SessionFamilyId = null);
