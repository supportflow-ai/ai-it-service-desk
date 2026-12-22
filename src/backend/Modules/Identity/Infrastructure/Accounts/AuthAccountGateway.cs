using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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

    public async Task<AccountCreation> CreateRequesterAsync(string email, string password, string? fullName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            return new(null, ["Email and password are required."]);
        if (await users.FindByEmailAsync(email) is not null)
            return new(null, ["Email is already registered."]);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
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

    public async Task<PasswordSignIn?> SignInAsync(string email, string password, DateTime now, CancellationToken cancellationToken)
    {
        string? rawRefreshToken = null;
        // Lưu refresh token trong cùng giao dịch đang giữ khóa dòng người dùng: đổi/đặt lại mật khẩu hoặc đổi vai trò
        // chạy song song phải chờ, rồi thu hồi luôn token này; không còn khe giữa kiểm mật khẩu và lưu token.
        var user = await VerifyPasswordAsync(email, password, async verified =>
        {
            var (token, raw) = RefreshTokenIssuer.Issue(verified.Id, now);
            context.Set<RefreshToken>().Add(token);
            await context.SaveChangesAsync(cancellationToken);
            rawRefreshToken = raw;
        }, cancellationToken);
        return user is null || rawRefreshToken is null ? null : new PasswordSignIn(user, rawRefreshToken);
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
            return null;
        }
        if (!await users.CheckPasswordAsync(user, password))
        {
            var failed = await users.AccessFailedAsync(user);
            IdentityAccountHelpers.EnsureSecurityWrite(failed);
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var reset = await users.ResetAccessFailedCountAsync(user);
        IdentityAccountHelpers.EnsureSecurityWrite(reset);
        if (await users.IsLockedOutAsync(user)) return null;
        await onVerified(user);
        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
