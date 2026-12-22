using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Common;

/// <summary>
/// Tạo payload thông báo và khóa chống trùng chuẩn cho các sự kiện cốt lõi của module Ticketing.
/// </summary>
internal static class TicketNotificationHelper
{
    public const string EntityTypeTicket = "Ticket";

    public static async Task SafeEnqueueAsync(
        INotificationPublisher? publisher,
        IReadOnlyCollection<NotificationDispatch> items,
        CancellationToken cancellationToken)
    {
        if (publisher is null || items.Count == 0) return;
        try
        {
            await publisher.EnqueueAsync(items, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Lỗi thông báo không bao giờ được làm hỏng giao dịch nghiệp vụ chính của ticket.
        }
    }

    public static IReadOnlyList<NotificationDispatch> BuildTicketCreated(
        TicketDto ticket,
        IReadOnlyCollection<Guid> teamMemberIds)
    {
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var dispatches = new List<NotificationDispatch>();

        if (ticket.RequesterId != Guid.Empty)
        {
            dispatches.Add(new NotificationDispatch(
                EventType: "TicketCreated",
                RecipientUserId: ticket.RequesterId,
                Title: $"Đã tiếp nhận yêu cầu {label}",
                Body: $"Yêu cầu \"{ticket.Title}\" đã được tạo thành công và đang chờ xử lý.",
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Đã tiếp nhận yêu cầu hỗ trợ IT"),
                EmailBody: $"Yêu cầu {label} - \"{ticket.Title}\" đã được tiếp nhận và sẽ sớm được đội hỗ trợ xử lý.",
                DeduplicationKey: $"ticket:{ticket.Id}:created:{ticket.RequesterId}"));
        }

        foreach (var memberId in teamMemberIds.Distinct())
        {
            if (memberId == Guid.Empty || memberId == ticket.RequesterId) continue;
            dispatches.Add(new NotificationDispatch(
                EventType: "TicketCreated",
                RecipientUserId: memberId,
                Title: $"Yêu cầu mới {label}",
                Body: $"Nhóm của bạn vừa nhận yêu cầu mới: \"{ticket.Title}\".",
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Yêu cầu hỗ trợ mới cần xử lý"),
                EmailBody: $"Có yêu cầu mới {label} - \"{ticket.Title}\" được chuyển vào hàng đợi của nhóm bạn.",
                DeduplicationKey: $"ticket:{ticket.Id}:created:{memberId}"));
        }

        return dispatches;
    }

    public static IReadOnlyList<NotificationDispatch> BuildTicketAssigned(
        TicketDto ticket,
        Guid assigneeId,
        Guid actorId)
    {
        if (assigneeId == Guid.Empty || assigneeId == actorId) return [];
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        return
        [
            new NotificationDispatch(
                EventType: "TicketAssigned",
                RecipientUserId: assigneeId,
                Title: $"Bạn được phân công {label}",
                Body: $"Yêu cầu \"{ticket.Title}\" vừa được phân công cho bạn.",
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Bạn được phân công xử lý yêu cầu"),
                EmailBody: $"Yêu cầu {label} - \"{ticket.Title}\" đã được phân công cho bạn xử lý.",
                DeduplicationKey: $"ticket:{ticket.Id}:assign:{ticket.Revision}:{assigneeId}")
        ];
    }

    public static IReadOnlyList<NotificationDispatch> BuildTicketTransferred(
        TicketDto ticket,
        string targetTeamName,
        IReadOnlyCollection<Guid> targetMemberIds,
        Guid actorId)
    {
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var dispatches = new List<NotificationDispatch>();
        var recipients = targetMemberIds
            .Append(ticket.RequesterId)
            .Where(id => id != Guid.Empty && id != actorId)
            .Distinct();

        foreach (var recipientId in recipients)
        {
            var isRequester = recipientId == ticket.RequesterId;
            var body = isRequester
                ? $"Yêu cầu \"{ticket.Title}\" đã được chuyển sang nhóm {targetTeamName}."
                : $"Yêu cầu \"{ticket.Title}\" vừa được chuyển đến nhóm {targetTeamName}.";
            dispatches.Add(new NotificationDispatch(
                EventType: "TicketTransferred",
                RecipientUserId: recipientId,
                Title: $"Chuyển nhóm xử lý {label}",
                Body: body,
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Yêu cầu được chuyển nhóm xử lý"),
                EmailBody: body,
                DeduplicationKey: $"ticket:{ticket.Id}:transfer:{ticket.Revision}:{recipientId}"));
        }

        return dispatches;
    }

    public static IReadOnlyList<NotificationDispatch> BuildPublicCommentAdded(
        Ticket ticket,
        Guid commentId,
        string authorName,
        IReadOnlyCollection<Guid> recipientIds,
        Guid actorId)
    {
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var dispatches = new List<NotificationDispatch>();
        foreach (var recipientId in recipientIds.Distinct())
        {
            if (recipientId == Guid.Empty || recipientId == actorId) continue;
            dispatches.Add(new NotificationDispatch(
                EventType: "TicketCommentAdded",
                RecipientUserId: recipientId,
                Title: $"Bình luận mới trên {label}",
                Body: $"{authorName} vừa phản hồi trên yêu cầu \"{ticket.Title}\".",
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Có phản hồi mới"),
                EmailBody: $"{authorName} vừa gửi một phản hồi công khai trên yêu cầu {label} - \"{ticket.Title}\".",
                DeduplicationKey: $"ticket:{ticket.Id}:comment:{commentId}:{recipientId}"));
        }
        return dispatches;
    }

    public static IReadOnlyList<NotificationDispatch> BuildStatusChangedForRequester(
        TicketDto ticket,
        TicketStatus newStatus,
        Guid actorId)
    {
        if (ticket.RequesterId == Guid.Empty || ticket.RequesterId == actorId) return [];
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var (eventType, title, body, emailSubject) = newStatus switch
        {
            TicketStatus.Resolved => (
                "TicketResolved",
                $"Yêu cầu {label} đã được giải quyết",
                $"Yêu cầu \"{ticket.Title}\" đã được đánh dấu giải quyết xong. Vui lòng kiểm tra và xác nhận đóng phiếu.",
                $"[{label}] Yêu cầu hỗ trợ đã được giải quyết"),
            TicketStatus.PendingUser => (
                "TicketPendingUser",
                $"Cần phản hồi cho {label}",
                $"Yêu cầu \"{ticket.Title}\" đang chờ bạn cung cấp thêm thông tin để tiếp tục xử lý.",
                $"[{label}] Đang chờ bạn phản hồi"),
            _ => (string.Empty, string.Empty, string.Empty, string.Empty)
        };

        if (eventType.Length == 0) return [];
        return
        [
            new NotificationDispatch(
                EventType: eventType,
                RecipientUserId: ticket.RequesterId,
                Title: title,
                Body: body,
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject(emailSubject),
                EmailBody: body,
                DeduplicationKey: $"ticket:{ticket.Id}:status:{(int)newStatus}:{ticket.Revision}:{ticket.RequesterId}")
        ];
    }

    public static IReadOnlyList<NotificationDispatch> BuildSlaBreached(
        Ticket ticket,
        IReadOnlyCollection<string> breachedClocks,
        IReadOnlyCollection<Guid> recipientIds)
    {
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var dispatches = new List<NotificationDispatch>();
        foreach (var clock in breachedClocks)
        {
            var clockLabel = clock == "first_response" ? "phản hồi đầu tiên" : "giải quyết";
            foreach (var recipientId in recipientIds.Distinct())
            {
                if (recipientId == Guid.Empty) continue;
                dispatches.Add(new NotificationDispatch(
                    EventType: "SlaBreached",
                    RecipientUserId: recipientId,
                    Title: $"Vi phạm SLA {clockLabel}: {label}",
                    Body: $"Yêu cầu \"{ticket.Title}\" đã vượt ngưỡng SLA {clockLabel}.",
                    EntityType: EntityTypeTicket,
                    EntityId: ticket.Id,
                    EmailSubject: SanitizeEmailSubject($"[{label}] Cảnh báo vi phạm SLA {clockLabel}"),
                    EmailBody: $"Yêu cầu {label} - \"{ticket.Title}\" đã vi phạm cam kết SLA {clockLabel}. Vui lòng ưu tiên xử lý.",
                    DeduplicationKey: SlaBreachedKey(ticket.Id, clock, recipientId)));
            }
        }
        return dispatches;
    }

    public static IReadOnlyList<NotificationDispatch> BuildSlaAtRisk(
        Ticket ticket,
        string clock,
        IReadOnlyCollection<Guid> recipientIds)
    {
        var label = TicketLabel(ticket.TicketNumber, ticket.Id);
        var clockLabel = clock == "first_response" ? "phản hồi đầu tiên" : "giải quyết";
        var dispatches = new List<NotificationDispatch>();
        foreach (var recipientId in recipientIds.Distinct())
        {
            if (recipientId == Guid.Empty) continue;
            dispatches.Add(new NotificationDispatch(
                EventType: "SlaAtRisk",
                RecipientUserId: recipientId,
                Title: $"Sắp vi phạm SLA {clockLabel}: {label}",
                Body: $"Yêu cầu \"{ticket.Title}\" sắp chạm ngưỡng SLA {clockLabel}.",
                EntityType: EntityTypeTicket,
                EntityId: ticket.Id,
                EmailSubject: SanitizeEmailSubject($"[{label}] Cảnh báo sắp vi phạm SLA {clockLabel}"),
                EmailBody: $"Yêu cầu {label} - \"{ticket.Title}\" sắp chạm ngưỡng SLA {clockLabel}. Vui lòng kiểm tra sớm.",
                DeduplicationKey: SlaAtRiskKey(ticket.Id, clock, recipientId)));
        }
        return dispatches;
    }

    public static string SlaBreachedKey(Guid ticketId, string clock, Guid recipientId) =>
        $"ticket:{ticketId}:sla:{clock}:breached:{recipientId}";

    public static string SlaAtRiskKey(Guid ticketId, string clock, Guid recipientId) =>
        $"ticket:{ticketId}:sla:{clock}:atrisk:{recipientId}";

    private static string TicketLabel(string? ticketNumber, Guid ticketId) =>
        string.IsNullOrWhiteSpace(ticketNumber) ? ticketId.ToString("N")[..8].ToUpperInvariant() : ticketNumber;

    private static string SanitizeEmailSubject(string subject) => subject.Replace('\r', ' ').Replace('\n', ' ');
}
