using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Persistence;

internal sealed class PostgresSecurityAuditLogStore(DbContext context) : ISecurityAuditLogStore
{
    public async Task<SecurityAuditLogPage> ListAsync(SecurityAuditQuery query, string? ownUserId, CancellationToken cancellationToken)
    {
        var logs = context.Set<SecurityAuditLog>().AsNoTracking();
        if (ownUserId is not null)
            logs = logs.Where(log => log.ActorUserId == ownUserId || log.TargetUserId == ownUserId);
        if (!string.IsNullOrWhiteSpace(query.EventType)) logs = logs.Where(log => log.EventType == query.EventType);
        if (!string.IsNullOrWhiteSpace(query.UserId))
            logs = logs.Where(log => log.ActorUserId == query.UserId || log.TargetUserId == query.UserId);
        if (!string.IsNullOrWhiteSpace(query.Outcome)) logs = logs.Where(log => log.Outcome == query.Outcome);
        if (query.From.HasValue) logs = logs.Where(log => log.CreatedAt >= query.From.Value);
        if (query.To.HasValue) logs = logs.Where(log => log.CreatedAt <= query.To.Value);
        var total = await logs.CountAsync(cancellationToken);
        var offset = (int)(((long)query.Page - 1) * query.PageSize);
        var items = await logs.OrderByDescending(log => log.CreatedAt).ThenByDescending(log => log.Id)
            .Skip(offset).Take(query.PageSize)
            .Select(log => new SecurityAuditLogRow(log.Id, log.EventType, log.ActorUserId, log.TargetUserId, log.Outcome,
                log.IpAddress, log.UserAgent, log.DetailCode, log.CreatedAt))
            .ToArrayAsync(cancellationToken);
        return new SecurityAuditLogPage(items, query.Page, query.PageSize, total);
    }
}
