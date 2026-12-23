using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

/// <summary>
/// Hàm tiện ích dùng chung cho các gateway tài khoản (Composition over Inheritance).
/// </summary>
internal static class IdentityAccountHelpers
{
    internal static void EnsureSecurityWrite(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("identity_security_write_failed");
    }

    internal static Task LockAdminRoleAsync(DbContext context, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM public.\"AspNetRoles\" WHERE \"NormalizedName\" = {RoleNames.Admin.ToUpperInvariant()} FOR UPDATE",
            cancellationToken);

    /// <summary>Thu hồi mọi refresh token còn hiệu lực của người dùng trong giao dịch hiện tại.</summary>
    internal static Task<int> RevokeSessionsAsync(DbContext context, string userId, DateTime revokedAt, CancellationToken cancellationToken) =>
        context.Set<RefreshToken>()
            .Where(r => r.UserId == userId && r.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAt, revokedAt), cancellationToken);

    internal static async Task<UserInfo> ToUserAsync(
        UserManager<IdentityUser> users,
        DbContext context,
        IdentityUser user,
        IObjectStorageService storage,
        CancellationToken cancellationToken = default)
    {
        var profile = await context.Set<UserProfile>().AsNoTracking()
            .Where(value => value.UserId == user.Id)
            .Select(value => new { value.DepartmentId, value.AvatarUrl, value.AvatarStorageKey, value.MustChangePassword, DepartmentName = value.Department == null ? null : value.Department.Name })
            .SingleOrDefaultAsync(cancellationToken);
        var avatarUrl = profile?.AvatarStorageKey is { } storageKey
            ? await storage.GetPresignedDownloadUrlAsync(storage.DefaultBucket, storageKey,
                storage.DownloadExpirySeconds, cancellationToken, inline: true)
            : profile?.AvatarUrl;
        return new UserInfo
        {
            UserId = user.Id,
            Email = user.Email!,
            FullName = (await users.GetClaimsAsync(user)).FirstOrDefault(c => c.Type == ClaimTypes.Name)?.Value,
            PhoneNumber = user.PhoneNumber,
            Roles = (await users.GetRolesAsync(user)).ToArray(),
            SecurityStamp = user.SecurityStamp,
            DepartmentId = profile?.DepartmentId,
            DepartmentName = profile?.DepartmentName,
            AvatarUrl = avatarUrl,
            EmailConfirmed = user.EmailConfirmed,
            MfaEnabled = await context.Set<UserMfaSettings>().AsNoTracking()
                .AnyAsync(value => value.UserId == user.Id && value.IsEnabled, cancellationToken),
            MustChangePassword = profile?.MustChangePassword ?? false
        };
    }
}
