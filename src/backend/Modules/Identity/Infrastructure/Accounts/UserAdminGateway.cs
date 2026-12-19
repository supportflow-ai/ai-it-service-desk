using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class UserAdminGateway(UserManager<IdentityUser> users, DbContext context) : IUserAdminGateway
{
    public async Task<IReadOnlyList<UserDirectoryEntry>> GetUsersInRoleAsync(string roleName, CancellationToken cancellationToken)
    {
        var normalized = users.NormalizeName(roleName);
        return await (from link in context.Set<IdentityUserRole<string>>()
                      join role in context.Set<IdentityRole>() on link.RoleId equals role.Id
                      where role.NormalizedName == normalized
                      select new UserDirectoryEntry(link.UserId,
                          context.Set<IdentityUserClaim<string>>()
                              .Where(c => c.UserId == link.UserId && c.ClaimType == ClaimTypes.Name)
                              .OrderBy(c => c.Id).Select(c => c.ClaimValue).FirstOrDefault()))
            .ToListAsync(cancellationToken);
    }

    public async Task<AdminUserPage> ListAdminUsersAsync(int page, int pageSize, string? role, CancellationToken ct, string? query = null)
    {
        var memberships = from link in context.Set<IdentityUserRole<string>>()
                          join item in context.Set<IdentityRole>() on link.RoleId equals item.Id
                          select new { link.UserId, Role = item.Name! };
        var usersQuery = users.Users.AsNoTracking();
        if (role is not null)
            usersQuery = usersQuery.Where(user => memberships.Any(m => m.UserId == user.Id && m.Role == role));
        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{EscapeLike(query.Trim().ToLowerInvariant())}%";
            usersQuery = usersQuery.Where(user =>
                (user.Email != null && EF.Functions.Like(user.Email.ToLower(), pattern, "\\")) ||
                context.Set<IdentityUserClaim<string>>()
                    .Any(c => c.UserId == user.Id && c.ClaimType == ClaimTypes.Name && c.ClaimValue != null &&
                              EF.Functions.Like(c.ClaimValue.ToLower(), pattern, "\\")));
        }

        var now = DateTimeOffset.UtcNow;
        await using var snapshot = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var count = await usersQuery.CountAsync(ct);
        var pageRows = await usersQuery.Select(user => new
            {
                user.Id,
                user.Email,
                user.LockoutEnd,
                user.ConcurrencyStamp,
                Name = context.Set<IdentityUserClaim<string>>()
                    .Where(c => c.UserId == user.Id && c.ClaimType == ClaimTypes.Name)
                    .OrderBy(c => c.Id).Select(c => c.ClaimValue).FirstOrDefault()
            })
            .OrderBy(user => user.Name).ThenBy(user => user.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        var ids = pageRows.Select(row => row.Id).ToArray();
        var roles = (await memberships.Where(m => ids.Contains(m.UserId)).OrderBy(m => m.Role)
            .ToListAsync(ct)).ToLookup(m => m.UserId, m => m.Role);
        await snapshot.CommitAsync(ct);
        return new AdminUserPage(pageRows.Select(row => new AdminUserRow(
                row.Id,
                row.Name,
                roles[row.Id].ToArray(),
                row.ConcurrencyStamp ?? throw new InvalidOperationException(),
                row.Email,
                row.LockoutEnd != DateTimeOffset.MaxValue,
                row.LockoutEnd.HasValue && row.LockoutEnd.Value != DateTimeOffset.MaxValue && row.LockoutEnd.Value > now))
            .ToArray(),
            page, pageSize, count);
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    public async Task<IdentityOperationResult> AssignRolesAsync(
        string userId,
        IReadOnlyList<string> roles,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken,
        string? expectedVersion = null)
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
            throw new KeyNotFoundException();
        }

        await context.Entry(user).ReloadAsync(cancellationToken);
        if (expectedVersion is not null && user.ConcurrencyStamp != expectedVersion)
            throw new ServiceDesk.SharedKernel.Application.ConcurrencyConflictException();

        var currentRoles = await users.GetRolesAsync(user);
        if (currentRoles.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(roles))
            return IdentityOperationResult.Success();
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
