using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IGetSecurityAuditLogs
{
    Task<SecurityAuditLogPage> ExecuteAsync(SecurityAuditQuery query, CancellationToken cancellationToken = default);
}

public interface IGetOwnSecurityEvents
{
    Task<SecurityAuditLogPage> ExecuteAsync(SecurityAuditQuery query, CancellationToken cancellationToken = default);
}

internal sealed class SecurityAuditQueryUseCases(ISecurityAuditLogStore store, ICurrentUser currentUser) :
    IGetSecurityAuditLogs, IGetOwnSecurityEvents
{
    public Task<SecurityAuditLogPage> ExecuteAsync(SecurityAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Admin)) throw new UnauthorizedAccessException();
        return store.ListAsync(Validate(query), null, cancellationToken);
    }

    Task<SecurityAuditLogPage> IGetOwnSecurityEvents.ExecuteAsync(SecurityAuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = AuthenticatedActor.RequireId(currentUser).ToString();
        return store.ListAsync(Validate(query with { UserId = null }), userId, cancellationToken);
    }

    private static SecurityAuditQuery Validate(SecurityAuditQuery query)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(query), "Page must be positive and page size must be 1 to 100.");
        var offset = ((long)query.Page - 1) * query.PageSize;
        if (offset > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(query), "Page offset is too large.");
        if (query.From.HasValue && query.To.HasValue && query.From.Value > query.To.Value)
            throw new ArgumentException("From must be earlier than or equal to To.");
        return query;
    }
}
