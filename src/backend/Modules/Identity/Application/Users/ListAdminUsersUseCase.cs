using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IListAdminUsers
{
    Task<AdminUserPage> ExecuteAsync(int page, int pageSize, string? role, CancellationToken ct, string? query = null, Guid? departmentId = null);
}

internal sealed class ListAdminUsersUseCase(IUserAdminGateway accounts, ICurrentUser actor) : IListAdminUsers
{
    public Task<AdminUserPage> ExecuteAsync(int page, int pageSize, string? role, CancellationToken ct, string? query = null, Guid? departmentId = null)
    {
        _ = AuthenticatedActor.RequireId(actor);
        if (!actor.IsInRole(RoleNames.Admin)) throw new UnauthorizedAccessException();
        if (departmentId == Guid.Empty)
            throw new ArgumentException("Department ID is invalid.", nameof(departmentId));
        if (page < 1 || pageSize is < 1 or > 100 || ((long)page - 1) * pageSize > int.MaxValue
            || (role is not null && !RoleNames.All.Contains(role, StringComparer.Ordinal)))
            throw new ArgumentException("Invalid page or role.");
        if (query?.Length > 200)
            throw new ArgumentException("Search query cannot exceed 200 characters.", nameof(query));
        var normalizedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        return accounts.ListAdminUsersAsync(page, pageSize, role, ct, normalizedQuery, departmentId);
    }
}
