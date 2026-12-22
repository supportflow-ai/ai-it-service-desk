using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Domain;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Authorization;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

/// <summary>
/// Cài đặt truy vấn dữ liệu ticket trực tiếp trên cơ sở dữ liệu PostgreSQL (Read-only queries).
/// </summary>
internal sealed class PostgresTicketQueries(DbContext context, IClock clock) : ITicketQueries
{
    private readonly DbContext _context = context;

    public Task<PagedTicketResult> GetForRequesterAsync(
        Guid requesterId,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        GetForRequesterAsync(requesterId, page, pageSize, null, null, cancellationToken);

    /// <summary>Truy vấn danh sách vé có phân trang của một Requester.</summary>
    public async Task<PagedTicketResult> GetForRequesterAsync(
        Guid requesterId,
        int page,
        int pageSize,
        string? search = null,
        int? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Set<Ticket>()
            .AsNoTracking()
            .Where(ticket => ticket.RequesterId == requesterId);

        if (status.HasValue)
            query = query.Where(ticket => (int)ticket.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(search))
            query = ApplySearch(query, search);

        var totalCount = await query.CountAsync(cancellationToken);
        var rawTickets = await query
            .OrderByDescending(ticket => ticket.CreatedAt)
            .ThenByDescending(ticket => ticket.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ticket => new { Ticket = ticket, Xmin = EF.Property<uint>(ticket, "xmin") })
            .ToListAsync(cancellationToken);

        var evaluatedAt = clock.UtcNow.UtcDateTime;
        var tickets = rawTickets.Select(item => TicketProjection.ToDto(item.Ticket, item.Xmin, evaluatedAt)).ToList();

        return new PagedTicketResult(tickets, page, pageSize, totalCount);
    }

    /// <summary>Truy vấn chi tiết vé theo mã Id và phạm vi quyền đọc (TicketReadScope).</summary>
    public async Task<TicketDto?> GetByIdAsync(Guid id, TicketReadScope scope, CancellationToken cancellationToken)
    {
        var query = _context.Set<Ticket>().AsNoTracking().Where(ticket => ticket.Id == id);
        var result = await TicketScopeQuery.Apply(query, _context, scope)
            .Select(ticket => new { Ticket = ticket, Xmin = EF.Property<uint>(ticket, "xmin") })
            .FirstOrDefaultAsync(cancellationToken);

        return result is null ? null : TicketProjection.ToDto(result.Ticket, result.Xmin, clock.UtcNow.UtcDateTime);
    }

    /// <summary>Truy vấn hàng đợi vé cho nhân viên hỗ trợ (Agent Queue) có lọc và phân trang (tương thích backward).</summary>
    public Task<PagedTicketResult> GetAgentQueueAsync(
        Guid currentUserId,
        TicketReadScope readScope,
        int? status,
        string? categoryId,
        string? scope,
        string? priority,
        bool sortByPriority,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => GetAgentQueueAsync(currentUserId, readScope, status, categoryId, scope, priority, sortByPriority, page, pageSize, null, null, cancellationToken);

    public Task<PagedTicketResult> GetAgentQueueAsync(
        Guid currentUserId,
        TicketReadScope readScope,
        int? status,
        string? categoryId,
        string? scope,
        string? priority,
        bool sortByPriority,
        int page,
        int pageSize,
        string? slaStatus,
        DateTime? evaluatedAt,
        CancellationToken cancellationToken = default) =>
        GetAgentQueueAsync(currentUserId, readScope, status, categoryId, scope, priority, sortByPriority, page, pageSize,
            slaStatus, evaluatedAt, null, null, null, cancellationToken);

    /// <summary>Truy vấn hàng đợi vé cho nhân viên hỗ trợ (Agent Queue) có lọc SLA, evaluatedAt và phân trang.</summary>
    public async Task<PagedTicketResult> GetAgentQueueAsync(
        Guid currentUserId,
        TicketReadScope readScope,
        int? status,
        string? categoryId,
        string? scope,
        string? priority,
        bool sortByPriority,
        int page,
        int pageSize,
        string? slaStatus,
        DateTime? evaluatedAt,
        string? search,
        Guid? teamId,
        Guid? assigneeId,
        CancellationToken cancellationToken = default)
    {
        var query = TicketScopeQuery.Apply(_context.Set<Ticket>().AsNoTracking(), _context, readScope);

        if (status.HasValue)
        {
            query = query.Where(ticket => (int)ticket.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(categoryId))
        {
            query = query.Where(ticket => ticket.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(search))
            query = ApplySearch(query, search);
        if (teamId.HasValue)
            query = query.Where(ticket => ticket.SupportTeamId == teamId.Value);
        if (assigneeId.HasValue)
            query = query.Where(ticket => ticket.AssignedToId == assigneeId.Value);

        if (!string.IsNullOrWhiteSpace(priority))
        {
            if (!Enum.TryParse<Domain.Priority>(priority, true, out var parsedPriority))
                throw new ArgumentException("priority must be one of P1, P2, P3, P4");
            query = query.Where(ticket => ticket.Priority == parsedPriority);
        }

        if (string.Equals(scope, "unassigned", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(ticket => ticket.AssignedToId == null && ticket.Status != Domain.TicketStatus.Closed && ticket.Status != Domain.TicketStatus.Cancelled);
        }
        else if (string.Equals(scope, "my", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(ticket => ticket.AssignedToId == currentUserId && ticket.Status != Domain.TicketStatus.Closed && ticket.Status != Domain.TicketStatus.Cancelled);
        }

        var evalTime = evaluatedAt ?? clock.UtcNow.UtcDateTime;

        query = TicketSlaFilters.Apply(query, slaStatus, evalTime);

        var totalCount = await query.CountAsync(cancellationToken);
        var ordered = sortByPriority
            ? query.OrderBy(ticket => ticket.Priority).ThenByDescending(ticket => ticket.CreatedAt).ThenByDescending(ticket => ticket.Id)
            : query.OrderByDescending(ticket => ticket.CreatedAt).ThenByDescending(ticket => ticket.Id);

        var rawTickets = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ticket => new { Ticket = ticket, Xmin = EF.Property<uint>(ticket, "xmin") })
            .ToListAsync(cancellationToken);

        var tickets = rawTickets
            .Select(item => TicketProjection.ToDto(item.Ticket, item.Xmin, evalTime))
            .ToList();

        return new PagedTicketResult(tickets, page, pageSize, totalCount);
    }

    private static IQueryable<Ticket> ApplySearch(IQueryable<Ticket> query, string search)
    {
        var escaped = search.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
        var pattern = $"%{escaped}%";
        return query.Where(ticket =>
            EF.Functions.ILike(ticket.TicketNumber, pattern, "\\") ||
            EF.Functions.ILike(ticket.Title, pattern, "\\"));
    }
}
