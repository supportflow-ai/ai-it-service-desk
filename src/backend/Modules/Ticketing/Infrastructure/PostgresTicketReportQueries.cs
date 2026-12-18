using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresTicketReportQueries(
    DbContext context,
    IAgentDirectory agentDirectory) : ITicketReportQueries
{
    private IQueryable<Ticket> ApplyFilters(
        TicketReadScope readScope,
        DateTime? from,
        DateTime? to,
        Guid? teamId)
    {
        var query = context.Set<Ticket>().AsNoTracking();

        if (from.HasValue)
        {
            query = query.Where(t => t.CreatedAt >= from.Value);
        }

        if (to.HasValue)
        {
            query = query.Where(t => t.CreatedAt <= to.Value);
        }

        if (teamId.HasValue)
        {
            query = query.Where(t => t.SupportTeamId == teamId.Value);
        }

        return TicketScopeQuery.Apply(query, context, readScope);
    }

    public async Task<SlaPerformanceReportDto> GetSlaPerformanceAsync(
        TicketReadScope readScope,
        DateTime? from,
        DateTime? to,
        Guid? teamId,
        CancellationToken cancellationToken = default)
    {
        var query = ApplyFilters(readScope, from, to, teamId);

        var counts = await query.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Resolved = g.Count(t => t.Status == TicketStatus.Resolved || t.Status == TicketStatus.Closed),
            Applicable = g.Count(t => t.IsSlaApplicable),
            First = g.Count(t => t.IsSlaApplicable && t.FirstResponseBreached),
            Resolution = g.Count(t => t.IsSlaApplicable && t.ResolutionBreached),
            // Một câu SQL để số đếm và thời lượng dùng cùng snapshot PostgreSQL.
            Mtta = g.Average(t => t.FirstRespondedAt == null ? (double?)null
                : (t.FirstRespondedAt.Value - t.CreatedAt).TotalMinutes),
            // Phiếu mở lại vẫn có thể giữ ResolvedAt cũ.
            Mttr = g.Average(t => t.ResolvedAt != null && (t.Status == TicketStatus.Resolved || t.Status == TicketStatus.Closed)
                ? (double?)(t.ResolvedAt.Value - t.CreatedAt).TotalMinutes : null)
        }).SingleOrDefaultAsync(cancellationToken);
        if (counts is null)
            return new SlaPerformanceReportDto(0, 0, 0, 100.0, 0, 100.0, 0, 0);

        var total = counts.Total;
        var resolved = counts.Resolved;
        var applicable = counts.Applicable;
        var firstBreached = counts.First;
        var resolutionBreached = counts.Resolution;

        double ComplianceRate(int breached) =>
            applicable == 0 ? 100.0 : Math.Round((applicable - breached) / (double)applicable * 100.0, 1);

        return new SlaPerformanceReportDto(
            total,
            resolved,
            firstBreached,
            ComplianceRate(firstBreached),
            resolutionBreached,
            ComplianceRate(resolutionBreached),
            Math.Round(counts.Mtta ?? 0, 1),
            Math.Round(counts.Mttr ?? 0, 1));
    }

    public async Task<TicketDistributionReportDto> GetDistributionAsync(
        TicketReadScope readScope,
        DateTime? from,
        DateTime? to,
        Guid? teamId,
        CancellationToken cancellationToken = default)
    {
        var query = ApplyFilters(readScope, from, to, teamId);

        // Bốn chiều cùng đọc một snapshot dù có phiếu mới xen giữa các SELECT.
        await using var snapshot = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        // Phân bố theo trạng thái
        var statusGroups = await query
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byStatus = statusGroups.ToDictionary(g => g.Status.ToString(), g => g.Count);

        // Phân bố theo mức ưu tiên
        var priorityGroups = await query
            .GroupBy(t => t.Priority)
            .Select(g => new { Priority = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byPriority = priorityGroups.ToDictionary(
            g => g.Priority.HasValue ? g.Priority.Value.ToString() : "Unassigned",
            g => g.Count);

        // Phân bố theo danh mục
        var categoryGroups = await query
            .GroupBy(t => t.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byCategory = categoryGroups.ToDictionary(g => g.CategoryId, g => g.Count);

        // Phân bố khối lượng công việc theo Kỹ thuật viên
        var assigneeGroups = await query
            .Where(t => t.AssignedToId != null)
            .GroupBy(t => t.AssignedToId!.Value)
            .Select(g => new
            {
                AgentId = g.Key,
                ActiveCount = g.Count(t => t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed && t.Status != TicketStatus.Cancelled),
                ResolvedCount = g.Count(t => t.Status == TicketStatus.Resolved || t.Status == TicketStatus.Closed)
            })
            .ToListAsync(cancellationToken);

        await snapshot.CommitAsync(cancellationToken);
        var names = await agentDirectory.GetDisplayNamesAsync(assigneeGroups.Select(g => g.AgentId).ToArray(), cancellationToken);
        var workloads = assigneeGroups
            .Select(g => new AgentWorkloadDto(g.AgentId, names[g.AgentId], g.ActiveCount, g.ResolvedCount))
            .ToList();

        return new TicketDistributionReportDto(byStatus, byPriority, byCategory, workloads);
    }
}
