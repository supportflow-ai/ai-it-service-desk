using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Conversation;

public record AddCommentCommand(Guid TicketId, string Content, Guid? IdempotencyKey = null);

public interface IAddComment
{
    Task<TimelineItemDto> ExecuteAsync(AddCommentCommand command, CancellationToken cancellationToken = default);
}

internal sealed class AddCommentUseCase(
    ITicketWriter writer,
    ITicketTimelineStore timelineStore,
    IAgentDirectory agentDirectory,
    ICurrentUser currentUser,
    IClock clock,
    ISupportTeamMembershipReader? membershipReader = null,
    INotificationPublisher? notificationPublisher = null) : IAddComment
{
    public async Task<TimelineItemDto> ExecuteAsync(AddCommentCommand command, CancellationToken cancellationToken = default)
    {
        var actorId = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(command);

        var scope = TicketPermissions.ReadScopeFor(currentUser, actorId, includeOwner: true);
        Ticket? notificationTicket = null;
        string? notificationAuthorName = null;
        TimelineItemDto saved;
        if (command.IdempotencyKey is Guid key)
            saved = await timelineStore.ExecuteOnceAsync(command.TicketId, actorId, scope, false, key, command.Content,
                async locked =>
                {
                    return await WriteAsync(command, actorId, locked, cancellationToken, item =>
                    {
                        notificationTicket = locked;
                        notificationAuthorName = item.AuthorName;
                    });
                }, cancellationToken);
        else
            saved = await timelineStore.ExecuteScopedAsync(writer, command.TicketId, scope,
                ticket => WriteAsync(command, actorId, ticket, cancellationToken, item =>
                {
                    notificationTicket = ticket;
                    notificationAuthorName = item.AuthorName;
                }), cancellationToken);

        if (notificationTicket is not null && notificationAuthorName is not null && notificationPublisher is not null)
        {
            IReadOnlyList<Guid> recipients = [];
            try
            {
                var isStaff = TicketPermissions.IsStaff(currentUser);
                var isOwner = notificationTicket.IsOwnedBy(actorId);
                if (isStaff && !isOwner)
                    recipients = [notificationTicket.RequesterId];
                else if (notificationTicket.AssignedToId is { } assigneeId && assigneeId != actorId)
                    recipients = [assigneeId];
                else if (notificationTicket.SupportTeamId is { } teamId && membershipReader is not null)
                    recipients = await membershipReader.GetActiveMemberUserIdsAsync(teamId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                recipients = [];
            }

            await TicketNotificationHelper.SafeEnqueueAsync(
                notificationPublisher,
                TicketNotificationHelper.BuildPublicCommentAdded(notificationTicket, saved.Id, notificationAuthorName, recipients, actorId),
                cancellationToken);
        }
        return saved;
    }

    private async Task<TimelineItemDto> WriteAsync(AddCommentCommand command, Guid actorId, Ticket ticket,
        CancellationToken cancellationToken, Action<TimelineItemDto>? onCreated = null)
    {

        // Kiểm quyền xem trước trạng thái: ticket của người khác luôn trả 404, không lộ là đã đóng hay hủy.
        var isStaff = TicketPermissions.IsStaff(currentUser);
        var isOwner = ticket.IsOwnedBy(actorId);
        if (!isStaff && !isOwner)
            throw new KeyNotFoundException("Ticket not found.");

        if (ticket.Status is TicketStatus.Closed or TicketStatus.Cancelled)
            throw new ArgumentException("Không thể thêm bình luận vào vé đã kết thúc.");

        var authorName = await agentDirectory.GetDisplayNameAsync(actorId, cancellationToken);
        var authorRole = TicketPermissions.DisplayRoleFor(currentUser);

        var now = clock.UtcNow.UtcDateTime;

        // BIZ-02: Chống gửi bình luận trùng lặp cùng tác giả/vé trong 30 giây
        // Domain kiểm nội dung trước mọi truy vấn: thiếu nội dung trả 400.
        var comment = TicketComment.CreatePublic(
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
            isInternal: false,
            now.AddSeconds(-30),
            cancellationToken);

        if (recentDuplicate is not null)
        {
            return recentDuplicate;
        }

        var ticketModified = false;
        TicketComment? resumeAudit = null;

        // DEC-03: Người dùng sở hữu phản hồi trong PendingUser tự động resume InProgress
        if (isOwner && ticket.Status == TicketStatus.PendingUser)
        {
            ticket.ResumeFromPending(now);
            resumeAudit = TicketComment.CreatePublic(
                ticket.Id,
                actorId,
                SystemAuthor.Name,
                SystemAuthor.Role,
                "Tự động tiếp tục xử lý phiếu sau phản hồi của người dùng.",
                now);
            ticketModified = true;
        }

        // First Response: Phản hồi công khai đầu tiên từ Staff (không phải chủ sở hữu)
        if (isStaff && !isOwner && ticket.IsSlaApplicable && !ticket.FirstRespondedAt.HasValue)
        {
            ticket.RecordFirstResponse(now);
            ticketModified = true;
        }

        // Kiểm lại trạng thái trong giao dịch ghi: ticket có thể vừa bị đóng sau lần kiểm ở trên.
        var saved = ticketModified
            ? await timelineStore.AddToOpenTicketAsync(comment, ticket, resumeAudit, cancellationToken)
            : await timelineStore.AddToOpenTicketAsync(comment, cancellationToken);
        onCreated?.Invoke(saved);

        return saved;
    }
}
