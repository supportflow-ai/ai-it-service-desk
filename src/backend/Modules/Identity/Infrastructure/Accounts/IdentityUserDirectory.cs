using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

/// <summary>
/// Danh bạ người dùng đọc từ bảng ASP.NET Core Identity. Chỉ dùng <see cref="DbContext"/> (không cần UserManager)
/// để host nền như Worker cũng đăng ký được.
/// </summary>
internal sealed class IdentityUserDirectory(DbContext context) : IUserDirectory
{
    public async Task<bool> IsInAnyRoleAsync(Guid userId, IReadOnlyCollection<string> roleNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleNames);
        if (roleNames.Count == 0) return false;
        var id = userId.ToString();
        var names = roleNames.ToArray();
        return await (from userRole in context.Set<IdentityUserRole<string>>().AsNoTracking()
                      join role in context.Set<IdentityRole>().AsNoTracking() on userRole.RoleId equals role.Id
                      where userRole.UserId == id && role.Name != null && names.Contains(role.Name)
                      select userRole).AnyAsync(cancellationToken);
    }

    public async Task<string?> FindDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var id = userId.ToString();
        if (!await context.Set<IdentityUser>().AsNoTracking().AnyAsync(u => u.Id == id, cancellationToken))
            return null;
        return await context.Set<IdentityUserClaim<string>>().AsNoTracking()
            .Where(c => c.UserId == id && c.ClaimType == ClaimTypes.Name)
            .Select(c => c.ClaimValue)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> FindDisplayNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0) return new Dictionary<Guid, string>();
        var ids = userIds.Select(id => id.ToString()).Distinct().ToArray();
        var claims = await context.Set<IdentityUserClaim<string>>().AsNoTracking()
            .Where(c => ids.Contains(c.UserId) && c.ClaimType == ClaimTypes.Name && c.ClaimValue != null)
            .Select(c => new { c.UserId, c.ClaimValue })
            .ToListAsync(cancellationToken);
        return claims.GroupBy(c => c.UserId).ToDictionary(g => Guid.Parse(g.Key), g => g.First().ClaimValue!);
    }

    public Task<Guid?> FindDepartmentIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        context.Set<UserProfile>().AsNoTracking()
            .Where(profile => profile.UserId == userId.ToString())
            .Select(profile => profile.DepartmentId)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<string?> FindEmailAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var id = userId.ToString();
        return context.Set<IdentityUser>().AsNoTracking()
            .Where(u => u.Id == id && u.Email != null && u.Email != "")
            .Select(u => u.Email)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> FindEmailsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0) return new Dictionary<Guid, string>();
        var ids = userIds.Select(id => id.ToString()).Distinct().ToArray();
        var users = await context.Set<IdentityUser>().AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.Email != null && u.Email != "")
            .Select(u => new { u.Id, u.Email })
            .ToListAsync(cancellationToken);
        return users
            .Select(u => (Parsed: Guid.TryParse(u.Id, out var parsed) ? parsed : Guid.Empty, u.Email))
            .Where(item => item.Parsed != Guid.Empty && !string.IsNullOrWhiteSpace(item.Email))
            .GroupBy(item => item.Parsed)
            .ToDictionary(g => g.Key, g => g.First().Email!);
    }
}
