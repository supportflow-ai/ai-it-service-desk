using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Idempotency;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresTicketTimelineStore(DbContext context, ITicketWriter writer, IClock clock) : ITicketTimelineStore
{
    internal const string TerminalTicketMessage = "Không thể thêm bình luận vào vé đã kết thúc.";

    public async Task<TimelineItemDto> ExecuteScopedAsync(ITicketWriter writer, Guid ticketId, TicketReadScope scope,
        Func<Ticket, Task<TimelineItemDto>> write, CancellationToken cancellationToken = default)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var ticket = await writer.GetForUpdateAsync(ticketId, scope, cancellationToken)
            ?? throw new KeyNotFoundException("Ticket not found.");
        var result = await write(ticket);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<TimelineItemDto> ExecuteOnceAsync(Guid ticketId, Guid actorId, TicketReadScope scope,
        bool isInternal, Guid key, string content, Func<Ticket, Task<TimelineItemDto>> write, CancellationToken ct)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        // Khóa phiếu và kiểm lại quyền trước khi tra cứu, kể cả khi chỉ phát lại kết quả.
        var ticket = await writer.GetForUpdateAsync(ticketId, scope, ct)
            ?? throw new KeyNotFoundException("Ticket not found.");
        var now = clock.UtcNow.UtcDateTime;
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content?.Trim() ?? "")));
        var receipts = context.Set<ConversationReceipt>();
        await receipts.Where(r => r.TicketId == ticketId && r.ActorId == actorId &&
            r.IsInternal == isInternal && r.Key == key && r.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        var receipt = await receipts.AsNoTracking().SingleOrDefaultAsync(r => r.ActorId == actorId &&
            r.TicketId == ticketId && r.IsInternal == isInternal && r.Key == key, ct);
        if (receipt is not null)
        {
            if (receipt.Fingerprint != fingerprint) throw new IdempotencyConflictException();
            var prior = await context.Set<TicketComment>().AsNoTracking().SingleAsync(c => c.Id == receipt.CommentId &&
                c.TicketId == ticketId && c.AuthorId == actorId && c.IsInternal == isInternal, ct);
            await transaction.CommitAsync(ct);
            return ToItem(prior);
        }

        var result = await write(ticket);
        receipts.Add(new ConversationReceipt
        {
            ActorId = actorId, TicketId = ticketId, IsInternal = isInternal, Key = key,
            Fingerprint = fingerprint, CommentId = result.Id, ExpiresAt = now.Add(PostgresTicketWriter.IdempotencyLifetime)
        });
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // PostgreSQL lưu tới microsecond. Phản hồi đầu và replay phải trùng cả dấu thời gian.
        return result with { CreatedAt = result.CreatedAt.AddTicks(-(result.CreatedAt.Ticks % 10)) };
    }

    public Task<TimelineItemDto> AddToOpenTicketAsync(TicketComment comment, CancellationToken cancellationToken = default) =>
        AddToOpenTicketAsync(comment, null, null, cancellationToken);

    public async Task<TimelineItemDto> AddToOpenTicketAsync(
        TicketComment comment,
        Ticket? ticket,
        TicketComment? systemAudit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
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
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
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
        return ToItem(comment);
    }

    private static TimelineItemDto ToItem(TicketComment comment) => new(
            comment.Id,
            comment.TicketId,
            comment.AuthorId,
            comment.AuthorName,
            comment.AuthorRole,
            comment.Content,
            comment.IsInternal,
            comment.CreatedAt);

    public async Task<IReadOnlyList<TimelineItemDto>> GetForTicketAsync(Guid ticketId, bool includeInternal, CancellationToken cancellationToken = default,
        DateTime? beforeCreatedAt = null, Guid? beforeId = null, int? limit = null)
    {
        if (beforeCreatedAt.HasValue != beforeId.HasValue)
            throw new ArgumentException("Both timeline cursor values must be provided together.");
        var query = context.Set<TicketComment>().AsNoTracking().Where(c => c.TicketId == ticketId);
        if (!includeInternal)
        {
            query = query.Where(c => !c.IsInternal);
        }

        if (beforeCreatedAt.HasValue && beforeId.HasValue)
            query = query.Where(c => c.CreatedAt < beforeCreatedAt.Value || (c.CreatedAt == beforeCreatedAt.Value && c.Id.CompareTo(beforeId.Value) < 0));

        var safeLimit = limit.HasValue ? Math.Clamp(limit.Value, 1, 200) : int.MaxValue;
        var ordered = beforeCreatedAt.HasValue
            ? query.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(safeLimit)
            : query.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Take(safeLimit);

        var items = await ordered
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
        if (beforeCreatedAt.HasValue) items.Reverse();
        return items;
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
