using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class AuthAccountGateway(UserManager<IdentityUser> users, DbContext context, IObjectStorageService storage) : IAuthAccountGateway
{
    private static readonly IdentityUser DummyUser = new() { UserName = "dummy", Email = "dummy@invalid" };
    private static readonly string DummyPasswordHash = new PasswordHasher<IdentityUser>().HashPassword(DummyUser, "Dummy@123456789!");

    public async Task<AccountCreation> CreateRequesterAsync(string email, string password, string? fullName, bool emailConfirmed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            return new(null, ["Email and password are required."]);
        if (await users.FindByEmailAsync(email) is not null)
            return new(null, ["Email is already registered."]);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = emailConfirmed };
        IdentityResult created;
        try
        {
            created = await users.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UserNameIndex" })
        {
            return new(null, ["Email is already registered."]);
        }
        if (!created.Succeeded) return new(null, created.Errors.Select(e => e.Description).ToArray());
        var assigned = await users.AddToRoleAsync(user, RoleNames.Requester);
        if (!assigned.Succeeded) return new(null, assigned.Errors.Select(e => e.Description).ToArray());
        if (!string.IsNullOrWhiteSpace(fullName))
        {
            var claim = await users.AddClaimAsync(user, new Claim(ClaimTypes.Name, fullName.Trim()));
            if (!claim.Succeeded) return new(null, claim.Errors.Select(e => e.Description).ToArray());
        }
        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(result, []);
    }

    public async Task<PasswordSignIn?> SignInAsync(string email, string password, DateTime now, bool requireEmailVerification,
        bool isBrowserSession, string? ipAddress, string? userAgent, CancellationToken cancellationToken)
    {
        string? rawRefreshToken = null;
        Guid? sessionFamilyId = null;
        string? mfaChallengeToken = null;
        var emailNotVerified = false;
        // Lưu refresh token trong cùng giao dịch đang giữ khóa dòng người dùng: đổi/đặt lại mật khẩu hoặc đổi vai trò
        // chạy song song phải chờ, rồi thu hồi luôn token này; không còn khe giữa kiểm mật khẩu và lưu token.
        var user = await VerifyPasswordAsync(email, password, async verified =>
        {
            if (requireEmailVerification && !verified.EmailConfirmed)
            {
                emailNotVerified = true;
                context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("LoginFailed", null, verified.Id, "Failure",
                    RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "EmailNotVerified", now));
                return;
            }

            if (await context.Set<UserMfaSettings>().AsNoTracking().AnyAsync(settings => settings.UserId == verified.Id && settings.IsEnabled, cancellationToken))
            {
                await context.Set<MfaLoginChallenge>().Where(challenge => challenge.UserId == verified.Id && challenge.ConsumedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(challenge => challenge.ConsumedAt, now), cancellationToken);
                mfaChallengeToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
                context.Set<MfaLoginChallenge>().Add(MfaLoginChallenge.Issue(verified.Id, TokenHasher.Hash(mfaChallengeToken), now, isBrowserSession));
                return;
            }

            var (token, raw) = RefreshTokenIssuer.Issue(verified.Id, now, RefreshTokenIssuer.CleanDeviceInfo(userAgent),
                RefreshTokenIssuer.CleanIpAddress(ipAddress));
            context.Set<RefreshToken>().Add(token);
            sessionFamilyId = token.FamilyId;
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("LoginSucceeded", verified.Id, verified.Id, "Success",
                RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), null, now));
            rawRefreshToken = raw;
        }, now, ipAddress, userAgent, cancellationToken);
        return user is null ? null : new PasswordSignIn(user, rawRefreshToken, mfaChallengeToken, emailNotVerified, sessionFamilyId);
    }

    public async Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return !string.IsNullOrWhiteSpace(email) && await users.FindByEmailAsync(email) is not null;
    }

    private async Task<UserInfo?> VerifyPasswordAsync(
        string email,
        string password,
        Func<IdentityUser, Task> onVerified,
        DateTime now,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password)) return null;
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        // Read committed + row lock: đảm bảo mọi replica quan sát trạng thái lockout mới nhất sau khi chờ.
        // Đọc snapshot mới mà không thay thế instance user đã được theo dõi trong scope này.
        var normalizedEmail = users.NormalizeEmail(email);
        var user = await context.Set<IdentityUser>().FromSqlInterpolated(
            $"SELECT * FROM public.\"AspNetUsers\" WHERE \"NormalizedEmail\" = {normalizedEmail} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (user is not null)
        {
            var tracked = context.ChangeTracker.Entries<IdentityUser>().SingleOrDefault(e => e.Entity.Id == user.Id);
            if (tracked is not null)
            {
                tracked.CurrentValues.SetValues(user);
                tracked.OriginalValues.SetValues(user);
                tracked.State = EntityState.Unchanged;
                user = tracked.Entity;
            }
            else context.Attach(user);
        }
        if (user is null || await users.IsLockedOutAsync(user))
        {
            // Thực hiện băm giả lập cùng chi phí PBKDF2 để tránh rò rỉ thông tin tồn tại/khóa tài khoản qua thời gian phản hồi.
            users.PasswordHasher.VerifyHashedPassword(DummyUser, DummyPasswordHash, password);
            if (user is not null)
                context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("AccountLockedOut", null, user.Id, "Failure",
                    RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "LockedOut", now));
            else
                context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("LoginFailed", null, null, "Failure",
                    RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "InvalidCredentials", now));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        if (!await users.CheckPasswordAsync(user, password))
        {
            var failed = await users.AccessFailedAsync(user);
            IdentityAccountHelpers.EnsureSecurityWrite(failed);
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("LoginFailed", null, user.Id, "Failure",
                RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "InvalidCredentials", now));
            if (await users.IsLockedOutAsync(user))
                context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("AccountLockedOut", null, user.Id, "Failure",
                    RefreshTokenIssuer.CleanIpAddress(ipAddress), RefreshTokenIssuer.CleanDeviceInfo(userAgent), "LockoutThresholdReached", now));
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var reset = await users.ResetAccessFailedCountAsync(user);
        IdentityAccountHelpers.EnsureSecurityWrite(reset);
        if (await users.IsLockedOutAsync(user)) return null;
        await onVerified(user);
        await context.SaveChangesAsync(cancellationToken);
        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
