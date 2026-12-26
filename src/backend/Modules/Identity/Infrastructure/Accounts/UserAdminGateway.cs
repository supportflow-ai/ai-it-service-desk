using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class UserAdminGateway(UserManager<IdentityUser> users, DbContext context, IObjectStorageService storage) : IUserAdminGateway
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

    public async Task<AdminUserPage> ListAdminUsersAsync(int page, int pageSize, string? role, CancellationToken ct, string? query = null, Guid? departmentId = null)
    {
        var memberships = from link in context.Set<IdentityUserRole<string>>()
                          join item in context.Set<IdentityRole>() on link.RoleId equals item.Id
                          select new { link.UserId, Role = item.Name! };
        var usersQuery = users.Users.AsNoTracking();
        if (role is not null)
            usersQuery = usersQuery.Where(user => memberships.Any(m => m.UserId == user.Id && m.Role == role));
        if (departmentId.HasValue)
            usersQuery = usersQuery.Where(user => context.Set<UserProfile>().Any(profile => profile.UserId == user.Id && profile.DepartmentId == departmentId));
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
        var pageRows = await (from user in usersQuery
            join profile in context.Set<UserProfile>().AsNoTracking() on user.Id equals profile.UserId into profiles
            from profile in profiles.DefaultIfEmpty()
            join department in context.Set<Department>().AsNoTracking() on profile.DepartmentId equals department.Id into departments
            from department in departments.DefaultIfEmpty()
            select new
            {
                user.Id,
                user.Email,
                user.LockoutEnd,
                user.ConcurrencyStamp,
                DepartmentId = profile == null ? (Guid?)null : profile.DepartmentId,
                DepartmentName = department == null ? null : department.Name,
                MustChangePassword = profile != null && profile.MustChangePassword,
                user.EmailConfirmed,
                MfaEnabled = context.Set<UserMfaSettings>().Any(settings => settings.UserId == user.Id && settings.IsEnabled),
                AvatarUrl = profile == null ? null : profile.AvatarUrl,
                AvatarStorageKey = profile == null ? null : profile.AvatarStorageKey,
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
        var adminRows = await Task.WhenAll(pageRows.Select(async row => new AdminUserRow(
                row.Id,
                row.Name,
                roles[row.Id].ToArray(),
                row.ConcurrencyStamp ?? throw new InvalidOperationException(),
                row.Email,
                row.LockoutEnd != DateTimeOffset.MaxValue,
                row.LockoutEnd.HasValue && row.LockoutEnd.Value != DateTimeOffset.MaxValue && row.LockoutEnd.Value > now,
                row.DepartmentId,
                row.DepartmentName,
                row.AvatarStorageKey is { } key
                    ? await storage.GetPresignedDownloadUrlAsync(storage.DefaultBucket, key,
                        storage.DownloadExpirySeconds, ct, inline: true)
                    : row.AvatarUrl,
                row.EmailConfirmed,
                row.MfaEnabled,
                row.MustChangePassword)));
        return new AdminUserPage(adminRows,
            page, pageSize, count);
    }

    public async Task<AccountCreation> CreateAdminUserAsync(
        string email, string password, string? fullName, string? phoneNumber, IReadOnlyList<string> roles,
        Guid? departmentId, bool emailConfirmed, bool mustChangePassword, string? actorUserId, DateTime now, CancellationToken cancellationToken)
    {
        if (await users.FindByEmailAsync(email) is not null)
            throw new UserEmailConflictException();

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var user = new IdentityUser
        {
            UserName = email,
            Email = email,
            PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim(),
            EmailConfirmed = emailConfirmed
        };
        IdentityResult created;
        try
        {
            created = await users.CreateAsync(user, password);
        }
        catch (DbUpdateException exception) when (exception.GetBaseException() is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new UserEmailConflictException();
        }
        if (!created.Succeeded)
        {
            if (created.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
                throw new UserEmailConflictException();
            return new(null, created.Errors.Select(error => error.Description).ToArray());
        }

        var assigned = await users.AddToRolesAsync(user, roles);
        if (!assigned.Succeeded) return new(null, assigned.Errors.Select(error => error.Description).ToArray());

        if (!string.IsNullOrWhiteSpace(fullName))
        {
            var claimed = await users.AddClaimAsync(user, new Claim(ClaimTypes.Name, fullName.Trim()));
            if (!claimed.Succeeded) return new(null, claimed.Errors.Select(error => error.Description).ToArray());
        }
        if (departmentId.HasValue || mustChangePassword)
        {
            var profile = UserProfile.Create(user.Id, departmentId, now);
            profile.SetMustChangePassword(mustChangePassword, now);
            context.Set<UserProfile>().Add(profile);
        }

        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("AdminUserCreated", actorUserId, user.Id, "Success", null, null, null, now));

        await context.SaveChangesAsync(cancellationToken);
        var result = await IdentityAccountHelpers.ToUserAsync(users, context, user, storage, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(result, []);
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private sealed class UserEmailConflictException() : ConflictException("Email is already registered.");

    public async Task<IdentityOperationResult> AssignRolesAsync(
        string userId,
        IReadOnlyList<string> roles,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken,
        string? expectedVersion = null,
        string? actorUserId = null)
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
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("UserRolesChanged", actorUserId, user.Id, "Success", null, null, null, revokeSessionsAt));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<IdentityOperationResult> SetUserStatusAsync(
        string userId,
        bool isActive,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken,
        string? actorUserId = null)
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
            await context.Set<MfaLoginChallenge>().Where(challenge => challenge.UserId == user.Id && challenge.ConsumedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(challenge => challenge.ConsumedAt, revokeSessionsAt), cancellationToken);
        }
        else
        {
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        }

        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("UserStatusChanged", actorUserId, user.Id, "Success", null, null,
            isActive ? "Activated" : "Disabled", revokeSessionsAt));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<IdentityOperationResult> UnlockUserAsync(string userId, CancellationToken cancellationToken, string? actorUserId = null)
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
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("UserUnlocked", actorUserId, user.Id, "Success", null, null, null, DateTime.UtcNow));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }
}
