using ServiceDesk.Modules.Identity.Application.Contracts;

namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface ISecurityAuditLogStore
{
    Task<SecurityAuditLogPage> ListAsync(SecurityAuditQuery query, string? ownUserId, CancellationToken cancellationToken);
}
