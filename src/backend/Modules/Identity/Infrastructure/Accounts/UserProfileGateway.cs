using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class UserProfileGateway(UserManager<IdentityUser> users, DbContext context, IObjectStorageService storage) : IUserProfileGateway
{
    public Task<bool> MustChangePasswordAsync(string userId, CancellationToken cancellationToken) =>
        context.Set<UserProfile>().AsNoTracking().Where(profile => profile.UserId == userId)
            .Select(profile => profile.MustChangePassword).SingleOrDefaultAsync(cancellationToken);

    public async Task<UserInfo?> FindByIdAsync(string userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        return user is null ? null : await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
    }

    public async Task<IdentityOperationResult> ChangePasswordAsync(
        string userId,
        string currentPassword,
        string newPassword,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null)
        {
            return IdentityOperationResult.Failed("User not found.");
        }

        if (await users.IsLockedOutAsync(user))
        {
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("AccountLockedOut", user.Id, user.Id, "Failure", null, null, "LockedOut", revokeSessionsAt));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return IdentityOperationResult.Failed("User is locked out.");
        }

        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            var passwordMismatch = result.Errors.Any(error => error.Code == "PasswordMismatch");
            var detailCode = passwordMismatch ? "InvalidCurrentPassword" : "PasswordPolicyFailed";
            if (passwordMismatch)
                IdentityAccountHelpers.EnsureSecurityWrite(await users.AccessFailedAsync(user));
            context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("ChangePasswordFailed", user.Id, user.Id, "Failure", null, null, detailCode, revokeSessionsAt));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return IdentityOperationResult.Failed(result.Errors.Select(e => e.Description));
        }

        await IdentityAccountHelpers.RevokeSessionsAsync(context, user.Id, revokeSessionsAt, cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.user_profiles (user_id, must_change_password, updated_at)
            VALUES ({user.Id}, false, {revokeSessionsAt})
            ON CONFLICT (user_id) DO UPDATE SET must_change_password = false, updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("PasswordChanged", user.Id, user.Id, "Success", null, null, null, revokeSessionsAt));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<UserInfo?> UpdateProfileAsync(string userId, string? fullName, string? phoneNumber, string? avatarUrl, bool clearAvatar, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null) return null;
        string? previousStorageKey = null;

        if (phoneNumber is not null)
        {
            user.PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        }

        if (fullName is not null)
        {
            var claims = await users.GetClaimsAsync(user);
            var existingClaim = claims.FirstOrDefault(c => c.Type == ClaimTypes.Name);
            var trimmedName = fullName.Trim();
            if (existingClaim is not null)
            {
                if (string.IsNullOrWhiteSpace(trimmedName))
                    IdentityAccountHelpers.EnsureSecurityWrite(await users.RemoveClaimAsync(user, existingClaim));
                else
                    IdentityAccountHelpers.EnsureSecurityWrite(await users.ReplaceClaimAsync(user, existingClaim, new Claim(ClaimTypes.Name, trimmedName)));
            }
            else if (!string.IsNullOrWhiteSpace(trimmedName))
            {
                IdentityAccountHelpers.EnsureSecurityWrite(await users.AddClaimAsync(user, new Claim(ClaimTypes.Name, trimmedName)));
            }
        }

        if (clearAvatar || avatarUrl is not null)
        {
            previousStorageKey = await context.Set<UserProfile>().Where(profile => profile.UserId == userId)
                .Select(profile => profile.AvatarStorageKey).SingleOrDefaultAsync(cancellationToken);
            await UpsertAvatarAsync(userId, clearAvatar ? null : avatarUrl, null, DateTime.UtcNow, cancellationToken);
        }

        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        await DeleteOldAvatarBestEffortAsync(previousStorageKey, null, cancellationToken);
        return result;
    }

    public async Task<UserInfo?> SetAvatarAsync(string userId, string? avatarUrl, string? storageKey, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null) return null;
        var previousStorageKey = await context.Set<UserProfile>().Where(profile => profile.UserId == userId)
            .Select(profile => profile.AvatarStorageKey).SingleOrDefaultAsync(cancellationToken);
        await UpsertAvatarAsync(userId, avatarUrl, storageKey, DateTime.UtcNow, cancellationToken);
        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await DeleteOldAvatarBestEffortAsync(previousStorageKey, storageKey, cancellationToken);
        return result;
    }

    private Task<int> UpsertAvatarAsync(string userId, string? avatarUrl, string? storageKey, DateTime updatedAt, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.user_profiles (user_id, avatar_url, avatar_storage_key, updated_at)
            VALUES ({userId}, {avatarUrl}, {storageKey}, {updatedAt})
            ON CONFLICT (user_id) DO UPDATE SET
                avatar_url = EXCLUDED.avatar_url,
                avatar_storage_key = EXCLUDED.avatar_storage_key,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);

    private async Task DeleteOldAvatarBestEffortAsync(string? previousStorageKey, string? currentStorageKey, CancellationToken cancellationToken)
    {
        if (previousStorageKey is null || string.Equals(previousStorageKey, currentStorageKey, StringComparison.Ordinal)) return;
        try { await storage.DeleteAsync(storage.DefaultBucket, previousStorageKey, cancellationToken); }
        catch (Exception) { }
    }

    public async Task<bool> UpdateDepartmentAsync(string userId, Guid? departmentId, DateTime updatedAt, CancellationToken cancellationToken)
    {
        if (!await users.Users.AnyAsync(user => user.Id == userId, cancellationToken)) return false;
        if (departmentId.HasValue && !await context.Set<Department>().AnyAsync(value => value.Id == departmentId.Value, cancellationToken))
            return false;

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.user_profiles (user_id, department_id, updated_at)
            VALUES ({userId}, {departmentId}, {updatedAt})
            ON CONFLICT (user_id) DO UPDATE SET
                department_id = EXCLUDED.department_id,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return true;
    }
}
