using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresTicketTimelineStore(DbContext context) : ITicketTimelineStore
{
    internal const string TerminalTicketMessage = "Không thể thêm bình luận vào vé đã kết thúc.";

    public Task<TimelineItemDto> AddToOpenTicketAsync(TicketComment comment, CancellationToken cancellationToken = default) =>
        AddToOpenTicketAsync(comment, null, null, cancellationToken);

    public async Task<TimelineItemDto> AddToOpenTicketAsync(
        TicketComment comment,
        Ticket? ticket,
        TicketComment? systemAudit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await TicketRowLock.RequireOpenAsync(context, comment.TicketId, TerminalTicketMessage, cancellationToken, serializeWrites: ticket is not null);

        if (ticket is not null)
        {
            if (systemAudit is not null)
            {
                if (systemAudit.TicketId != ticket.Id)
                    throw new ArgumentException("Audit must belong to the same ticket.", nameof(systemAudit));
                context.Set<TicketComment>().Add(systemAudit);
            }

            var entry = context.Entry(ticket);
            if (entry.State == EntityState.Detached)
            {
                context.Set<Ticket>().Attach(ticket);
                entry.State = EntityState.Modified;
            }
        }

        try
        {
            var result = await AddAsync(comment, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ServiceDesk.SharedKernel.Application.ConcurrencyConflictException();
        }
    }

    public async Task<TimelineItemDto> AddAsync(TicketComment comment, CancellationToken cancellationToken = default)
    {
        context.Set<TicketComment>().Add(comment);
        await context.SaveChangesAsync(cancellationToken);
        return new TimelineItemDto(
            comment.Id,
            comment.TicketId,
            comment.AuthorId,
            comment.AuthorName,
            comment.AuthorRole,
            comment.Content,
            comment.IsInternal,
            comment.CreatedAt);
    }

    public async Task<IReadOnlyList<TimelineItemDto>> GetForTicketAsync(Guid ticketId, bool includeInternal, CancellationToken cancellationToken = default)
    {
        var query = context.Set<TicketComment>().AsNoTracking().Where(c => c.TicketId == ticketId);
        if (!includeInternal)
        {
            query = query.Where(c => !c.IsInternal);
        }

        return await query
            .OrderBy(c => c.CreatedAt)
            .Select(c => new TimelineItemDto(
                c.Id,
                c.TicketId,
                c.AuthorId,
                c.AuthorName,
                c.AuthorRole,
                c.Content,
                c.IsInternal,
                c.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<TimelineItemDto?> FindRecentDuplicateAsync(
        Guid ticketId,
        Guid authorId,
        string content,
        bool isInternal,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default)
    {
        var normalizedContent = content.Trim();
        // Audit hệ thống mang AuthorId của người thao tác nên phải loại ra, nếu không bình luận trùng chữ sẽ bị nuốt.
        // shortcut: kiểm rồi ghi không nguyên tử, hai request đồng thời vẫn lọt; cần chặn tuyệt đối thì thêm Idempotency-Key.
        var existing = await context.Set<TicketComment>().AsNoTracking()
            .Where(c => c.TicketId == ticketId && c.AuthorId == authorId && c.IsInternal == isInternal &&
                c.AuthorRole != SystemAuthor.Role && c.CreatedAt >= sinceUtc && c.Content == normalizedContent)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return existing is null ? null : new TimelineItemDto(
            existing.Id,
            existing.TicketId,
            existing.AuthorId,
            existing.AuthorName,
            existing.AuthorRole,
            existing.Content,
            existing.IsInternal,
            existing.CreatedAt);
    }
}
