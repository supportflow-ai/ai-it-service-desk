using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Lifecycle;

/// <summary>Lệnh tạm dừng xử lý ticket sang PendingUser hoặc PendingExternal.</summary>
public record PendingTicketCommand(Guid Id, TicketStatus PendingStatus, uint? ExpectedRevision = null);

/// <summary>Hợp đồng use case tạm dừng xử lý ticket.</summary>
public interface IPendingTicket
{
    Task<TicketDto> ExecuteAsync(PendingTicketCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Xử lý tạm dừng xử lý vé (InProgress -> PendingUser hoặc PendingExternal):
/// - Yêu cầu người gọi là kỹ thuật viên được phân công, Trưởng nhóm phụ trách (active team), hoặc Admin.
/// - Trạng thái vé bắt buộc phải là InProgress.
/// - Tạm dừng đồng hồ Resolution SLA và ghi log hệ thống.
/// </summary>
internal sealed class PendingTicketUseCase(
    ITicketWriter writer,
    ISupportTeamMembershipReader membershipReader,
    ICurrentUser currentUser,
    IClock clock,
    INotificationPublisher? notificationPublisher = null,
    ITicketTransactionScope? transactionScope = null) : IPendingTicket
{
    public async Task<TicketDto> ExecuteAsync(PendingTicketCommand command, CancellationToken cancellationToken = default)
    {
        var actorId = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(command);

        var isStaff = TicketPermissions.IsStaff(currentUser);
        if (!isStaff)
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc Quản trị viên mới có quyền tạm dừng xử lý phiếu.");
        }

        var saved = await TicketTransactionScope.RunAsync(transactionScope, async _ =>
        {
            var scope = TicketPermissions.ReadScopeFor(currentUser, actorId);
            var ticket = await writer.GetForUpdateAsync(command.Id, scope, cancellationToken);
            if (ticket == null)
            {
                throw new KeyNotFoundException("Ticket not found.");
            }

            if (!await TicketPermissions.CanHandleAsync(currentUser, ticket, actorId, membershipReader, cancellationToken))
            {
                throw new UnauthorizedAccessException("Chỉ kỹ thuật viên được phân công, Trưởng nhóm phụ trách hoặc Quản trị viên mới có quyền tạm dừng xử lý phiếu.");
            }

            TicketCommandGuard.RequireCurrentRevision(writer, ticket, command.ExpectedRevision);

            var now = clock.UtcNow.UtcDateTime;
            TicketCommandGuard.ApplyRule(ticket, t => t.MarkPending(command.PendingStatus, now), includeArgumentErrors: true);

            var auditMessage = command.PendingStatus == TicketStatus.PendingUser
                ? "Yêu cầu đã được chuyển sang trạng thái chờ người dùng phản hồi."
                : "Yêu cầu đã được chuyển sang trạng thái chờ đối tác bên ngoài xử lý.";

            var saved = await TicketCommandGuard.SaveWithSystemAuditAsync(writer, ticket, actorId, auditMessage, now, cancellationToken);
            return saved;
            }, cancellationToken);
        if (command.PendingStatus == TicketStatus.PendingUser)
            await TicketNotificationHelper.SafeEnqueueAsync(
                notificationPublisher,
                TicketNotificationHelper.BuildStatusChangedForRequester(saved, TicketStatus.PendingUser, actorId),
                cancellationToken);
        return saved;
}
}
