using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Conversation;

public record AddInternalNoteCommand(Guid TicketId, string Content, Guid? IdempotencyKey = null);

public interface IAddInternalNote
{
    Task<TimelineItemDto> ExecuteAsync(AddInternalNoteCommand command, CancellationToken cancellationToken = default);
}

internal sealed class AddInternalNoteUseCase(
    ITicketWriter writer,
    ITicketTimelineStore timelineStore,
    IAgentDirectory agentDirectory,
    ICurrentUser currentUser,
    IClock clock) : IAddInternalNote
{
    public async Task<TimelineItemDto> ExecuteAsync(AddInternalNoteCommand command, CancellationToken cancellationToken = default)
    {
        var actorId = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(command);

        var isStaff = TicketPermissions.IsStaff(currentUser);
        if (!isStaff)
        {
            throw new UnauthorizedAccessException("Requester không có quyền tạo ghi chú nội bộ.");
        }

        var scope = TicketPermissions.ReadScopeFor(currentUser, actorId);
        if (command.IdempotencyKey is Guid key)
            return await timelineStore.ExecuteOnceAsync(command.TicketId, actorId, scope, true, key, command.Content,
                locked => WriteAsync(command, actorId, locked, cancellationToken), cancellationToken);

        var ticket = await writer.GetForUpdateAsync(command.TicketId, scope, cancellationToken);
        if (ticket == null) throw new KeyNotFoundException("Ticket not found.");
        return await WriteAsync(command, actorId, ticket, cancellationToken);
    }

    private async Task<TimelineItemDto> WriteAsync(AddInternalNoteCommand command, Guid actorId, Ticket ticket,
        CancellationToken cancellationToken)
    {

        var authorName = await agentDirectory.GetDisplayNameAsync(actorId, cancellationToken);
        var authorRole = TicketPermissions.DisplayRoleFor(currentUser);
        var now = clock.UtcNow.UtcDateTime;

        // BIZ-02: Chống gửi ghi chú nội bộ trùng lặp cùng tác giả/vé trong 30 giây
        // Domain kiểm nội dung trước mọi truy vấn: thiếu nội dung trả 400.
        var comment = TicketComment.CreateInternalNote(
            command.TicketId,
            actorId,
            authorName,
            authorRole,
            command.Content,
            now);

        var recentDuplicate = command.IdempotencyKey.HasValue ? null : await timelineStore.FindRecentDuplicateAsync(
            command.TicketId,
            actorId,
            comment.Content,
            isInternal: true,
            now.AddSeconds(-30),
            cancellationToken);

        if (recentDuplicate is not null)
        {
            return recentDuplicate;
        }

        return await timelineStore.AddAsync(comment, cancellationToken);
    }
}
