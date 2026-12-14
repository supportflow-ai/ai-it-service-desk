using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class UserAdminGateway(UserManager<IdentityUser> users, DbContext context) : IUserAdminGateway
{
    public async Task<IReadOnlyList<UserInfo>> GetUsersInRoleAsync(string roleName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var roleUsers = await users.GetUsersInRoleAsync(roleName);
        if (roleUsers.Count == 0) return [];

        // Hai truy vấn gom cho cả danh sách thay vì 2 truy vấn cho mỗi người dùng.
        var ids = roleUsers.Select(u => u.Id).ToArray();
        var names = (await context.Set<IdentityUserClaim<string>>().AsNoTracking()
                .Where(c => ids.Contains(c.UserId) && c.ClaimType == ClaimTypes.Name)
                .Select(c => new { c.UserId, c.ClaimValue })
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.UserId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().ClaimValue, StringComparer.Ordinal);
        var roles = (await (from userRole in context.Set<IdentityUserRole<string>>().AsNoTracking()
                            join role in context.Set<IdentityRole>().AsNoTracking() on userRole.RoleId equals role.Id
                            where ids.Contains(userRole.UserId) && role.Name != null
                            select new { userRole.UserId, RoleName = role.Name! })
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.UserId, r => r.RoleName, StringComparer.Ordinal);

        return roleUsers.Select(user => new UserInfo
        {
            UserId = user.Id,
            Email = user.Email!,
            FullName = names.GetValueOrDefault(user.Id),
            PhoneNumber = user.PhoneNumber,
            Roles = roles[user.Id].ToArray()
        }).ToArray();
    }

    public async Task<IdentityOperationResult> AssignRolesAsync(
        string userId,
        IReadOnlyList<string> roles,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        // Khóa dòng vai trò Admin: mọi lần gán vai trò chờ nhau tại đây, nên phép đếm Admin bên dưới luôn thấy
        // kết quả của lần trước và hai yêu cầu đồng thời không thể cùng gỡ hai Admin cuối cùng.
        await IdentityAccountHelpers.LockAdminRoleAsync(context, cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null)
        {
            return IdentityOperationResult.Failed("User not found.");
        }

        var currentRoles = await users.GetRolesAsync(user);
        if (currentRoles.Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase) &&
            !roles.Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase) &&
            (await users.GetUsersInRoleAsync(RoleNames.Admin)).Count(a => a.LockoutEnd != DateTimeOffset.MaxValue) <= 1)
        {
            return IdentityOperationResult.Failed("Không thể gỡ vai trò Admin của quản trị viên cuối cùng.");
        }

        var toRemove = currentRoles.Except(roles, StringComparer.OrdinalIgnoreCase).ToList();
        var toAdd = roles.Except(currentRoles, StringComparer.OrdinalIgnoreCase).ToList();

        if (toRemove.Count > 0)
        {
            var removeResult = await users.RemoveFromRolesAsync(user, toRemove);
            if (!removeResult.Succeeded)
            {
                return IdentityOperationResult.Failed(removeResult.Errors.Select(e => e.Description));
            }
        }

        if (toAdd.Count > 0)
        {
            var addResult = await users.AddToRolesAsync(user, toAdd);
            if (!addResult.Succeeded)
            {
                return IdentityOperationResult.Failed(addResult.Errors.Select(e => e.Description));
            }
        }

        // Đổi security stamp để mọi cookie/token dựa trên stamp cũ cũng mất hiệu lực, giống đổi mật khẩu.
        IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateSecurityStampAsync(user));
        await IdentityAccountHelpers.RevokeSessionsAsync(context, user.Id, revokeSessionsAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<IdentityOperationResult> SetUserStatusAsync(
        string userId,
        bool isActive,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!isActive)
        {
            await IdentityAccountHelpers.LockAdminRoleAsync(context, cancellationToken);
        }

        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return IdentityOperationResult.Failed("User not found.");

        if (!isActive)
        {
            var currentRoles = await users.GetRolesAsync(user);
            if (currentRoles.Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase))
            {
                var admins = await users.GetUsersInRoleAsync(RoleNames.Admin);
                var activeAdminCount = admins.Count(a => a.LockoutEnd != DateTimeOffset.MaxValue);
                if (activeAdminCount <= 1 && user.LockoutEnd != DateTimeOffset.MaxValue)
                    return IdentityOperationResult.Failed("Không thể vô hiệu hóa quản trị viên hoạt động cuối cùng.");
            }

            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateSecurityStampAsync(user));
            await IdentityAccountHelpers.RevokeSessionsAsync(context, user.Id, revokeSessionsAt, cancellationToken);
        }
        else
        {
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        }

        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<IdentityOperationResult> UnlockUserAsync(string userId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return IdentityOperationResult.Failed("User not found.");

        if (user.LockoutEnd == DateTimeOffset.MaxValue)
            return IdentityOperationResult.Failed("Tài khoản đã bị vô hiệu hóa chủ động; hãy kích hoạt lại qua chức năng đổi trạng thái.");

        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }
}
