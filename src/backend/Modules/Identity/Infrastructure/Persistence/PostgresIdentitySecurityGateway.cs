using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Persistence;

internal sealed class PostgresIdentitySecurityGateway(
    UserManager<IdentityUser> users,
    DbContext context,
    IObjectStorageService storage,
    IOtpCodeProtector codeProtector,
    MfaSecretProtector secretProtector) : IIdentitySecurityGateway
{
    public async Task<MfaSetupResponse?> SetupMfaAsync(string userId, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId) ?? throw new KeyNotFoundException();
        var secret = TotpAuthenticator.NewSecret();
        var encrypted = secretProtector.Protect(userId, secret);
        var settings = await context.Set<UserMfaSettings>().SingleOrDefaultAsync(value => value.UserId == userId, cancellationToken);
        if (settings?.IsEnabled == true) return null;
        if (settings is null) context.Set<UserMfaSettings>().Add(UserMfaSettings.Setup(userId, encrypted, now));
        else settings.ResetSetup(encrypted, now);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var label = Uri.EscapeDataString($"SupportFlowAI:{user.Email}");
        return new MfaSetupResponse(secret, $"otpauth://totp/{label}?secret={secret}&issuer=SupportFlowAI");
    }

    public async Task<IReadOnlyList<string>?> EnableMfaAsync(string userId, string code, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var settings = await LockedSettingsAsync(userId, cancellationToken);
        if (settings is null || settings.IsEnabled) return null;
        var secret = secretProtector.Unprotect(userId, settings.EncryptedSecret);
        var step = TotpAuthenticator.FindMatchingStep(secret, code, now);
        if (step is null)
        {
            await CommitMfaFailureAsync(userId, "MfaEnableFailed", now, cancellationToken);
            return null;
        }
        settings.Enable(step.Value, now);
        await context.Set<UserMfaRecoveryCode>().Where(value => value.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        var codes = NewRecoveryCodes();
        foreach (var recoveryCode in codes)
            context.Set<UserMfaRecoveryCode>().Add(UserMfaRecoveryCode.Create(userId, RecoveryHash(userId, recoveryCode), now));
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaEnabled", userId, userId, "Success", null, null, null, now));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return codes;
    }

    public async Task<IdentityOperationResult> DisableMfaAsync(string userId, string currentPassword, string code,
        bool useRecoveryCode, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        var settings = await LockedSettingsAsync(userId, cancellationToken);
        if (user is null || settings is null || !settings.IsEnabled)
            return IdentityOperationResult.Failed("Current password or MFA code is invalid.");
        await context.Entry(user).ReloadAsync(cancellationToken);
        if (await users.IsLockedOutAsync(user))
            return IdentityOperationResult.Failed("Current password or MFA code is invalid.");
        if (string.IsNullOrWhiteSpace(currentPassword) || !await users.CheckPasswordAsync(user, currentPassword))
        {
            var failedPassword = await users.AccessFailedAsync(user);
            IdentityAccountHelpers.EnsureSecurityWrite(failedPassword);
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaDisableFailed", userId, userId,
                "Failure", null, null, "InvalidPassword", now));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return IdentityOperationResult.Failed("Current password or MFA code is invalid.");
        }
        var valid = useRecoveryCode
            ? await ConsumeRecoveryCodeAsync(userId, code, now, cancellationToken)
            : ValidTotp(settings, userId, code, now, true);
        if (!valid)
        {
            await CommitMfaFailureAsync(userId, "MfaDisableFailed", now, cancellationToken);
            return IdentityOperationResult.Failed("Current password or MFA code is invalid.");
        }
        if (useRecoveryCode) await context.SaveChangesAsync(cancellationToken);
        if (useRecoveryCode)
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaRecoveryCodeUsed", userId, userId, "Success", null, null, null, now));
        settings.Disable(now);
        await context.Set<UserMfaRecoveryCode>().Where(value => value.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaDisabled", userId, userId, "Success", null, null, null, now));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<IReadOnlyList<string>?> RegenerateMfaRecoveryCodesAsync(string userId, string code, DateTime now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var settings = await LockedSettingsAsync(userId, cancellationToken);
        if (settings is null || !settings.IsEnabled)
        {
            await CommitMfaFailureAsync(userId, "MfaRecoveryCodesRegenerationFailed", now, cancellationToken, "MfaNotEnabled");
            return null;
        }
        if (!ValidTotp(settings, userId, code, now, true))
        {
            await CommitMfaFailureAsync(userId, "MfaRecoveryCodesRegenerationFailed", now, cancellationToken, "InvalidCode");
            return null;
        }
        await context.Set<UserMfaRecoveryCode>().Where(value => value.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        var codes = NewRecoveryCodes();
        foreach (var recoveryCode in codes)
            context.Set<UserMfaRecoveryCode>().Add(UserMfaRecoveryCode.Create(userId, RecoveryHash(userId, recoveryCode), now));
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaRecoveryCodesRegenerated", userId, userId, "Success", null, null, null, now));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return codes;
    }

    public async Task<MfaLoginVerification> CompleteMfaLoginAsync(string challengeToken, string code, bool useRecoveryCode,
        DateTime now, string? ipAddress, string? userAgent, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(challengeToken) || string.IsNullOrWhiteSpace(code)) return new(false);
        var tokenHash = TokenHasher.Hash(challengeToken);
        var userId = await context.Set<MfaLoginChallenge>().AsNoTracking()
            .Where(value => value.TokenHash == tokenHash).Select(value => value.UserId).SingleOrDefaultAsync(cancellationToken);
        if (userId is null) return new(false);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var challenge = (await context.Set<MfaLoginChallenge>().FromSqlInterpolated($"""
            SELECT * FROM public.mfa_login_challenges WHERE token_hash = {tokenHash} FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (challenge is null || !challenge.IsUsable(now)) return new(false);

        var settings = await LockedSettingsAsync(userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (settings is null || !settings.IsEnabled || user is null) return new(false);
        await context.Entry(user).ReloadAsync(cancellationToken);
        if (await users.IsLockedOutAsync(user))
        {
            challenge.Consume(now);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(false);
        }
        var valid = useRecoveryCode
            ? await ConsumeRecoveryCodeAsync(userId, code, now, cancellationToken)
            : ValidTotp(settings, userId, code, now, true);
        if (!valid)
        {
            challenge.MarkFailed();
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaChallengeFailed", null, userId, "Failure",
                RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "InvalidCode", now));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(false);
        }

        challenge.Consume(now);
        var (refreshToken, rawRefreshToken) = RefreshTokenIssuer.Issue(userId, now,
            RefreshTokenIssuer.CleanDeviceInfo(userAgent), RefreshTokenIssuer.CleanIpAddress(ipAddress));
        context.Set<RefreshToken>().Add(refreshToken);
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("LoginSucceeded", userId, userId, "Success",
            RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), null, now));
        if (useRecoveryCode)
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("MfaRecoveryCodeUsed", userId, userId, "Success",
                RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), null, now));
        var userInfo = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(true, userInfo, rawRefreshToken, challenge.IsBrowserSession, useRecoveryCode, refreshToken.FamilyId);
    }

    private async Task<UserMfaSettings?> LockedSettingsAsync(string userId, CancellationToken cancellationToken) =>
        (await context.Set<UserMfaSettings>().FromSqlInterpolated($"""
            SELECT * FROM public.user_mfa_settings WHERE user_id = {userId} FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();

    private async Task CommitMfaFailureAsync(string userId, string eventType, DateTime now, CancellationToken cancellationToken, string? detailCode = "InvalidCode")
    {
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create(eventType, userId, userId, "Failure", null, null, detailCode, now));
        await context.SaveChangesAsync(cancellationToken);
        await context.Database.CurrentTransaction!.CommitAsync(cancellationToken);
    }

    private bool ValidTotp(UserMfaSettings settings, string userId, string code, DateTime now, bool consume)
    {
        var step = TotpAuthenticator.FindMatchingStep(secretProtector.Unprotect(userId, settings.EncryptedSecret), code, now);
        if (step is null || settings.LastUsedTimeStep is { } used && step.Value <= used) return false;
        if (consume) settings.SetLastUsedStep(step.Value, now);
        return true;
    }

    private async Task<bool> ConsumeRecoveryCodeAsync(string userId, string code, DateTime now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var hash = RecoveryHash(userId, code.Trim().ToUpperInvariant());
        var recovery = (await context.Set<UserMfaRecoveryCode>().FromSqlInterpolated($"""
            SELECT * FROM public.user_mfa_recovery_codes
            WHERE user_id = {userId} AND code_hash = {hash} AND used_at IS NULL FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (recovery is null) return false;
        recovery.MarkUsed(now);
        return true;
    }

    private string RecoveryHash(string userId, string code) => codeProtector.Hash(userId, "MfaRecovery", code);

    private string[] NewRecoveryCodes()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return Enumerable.Range(0, 10).Select(_ =>
        {
            Span<char> characters = stackalloc char[8];
            for (var index = 0; index < characters.Length; index++)
                characters[index] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            return new string(characters[..4]) + "-" + new string(characters[4..]);
        }).ToArray();
    }
}
