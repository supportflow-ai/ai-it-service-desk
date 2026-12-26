using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Lifecycle;

/// <summary>Lệnh hoàn thành xử lý ticket (Resolve).</summary>
public record ResolveTicketCommand(Guid Id, string? ResolutionNote = null, uint? ExpectedRevision = null)
{
    public ResolveTicketCommand(Guid id, uint? expectedRevision) : this(id, null, expectedRevision) { }
}

/// <summary>Hợp đồng use case đánh dấu giải quyết vé.</summary>
public interface IResolveTicket
{
    Task<TicketDto> ExecuteAsync(ResolveTicketCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Xử lý đánh dấu hoàn thành vé:
/// - Yêu cầu người gọi có vai trò Agent hoặc Admin.
/// - Trạng thái vé bắt buộc phải là InProgress.
/// - Chuyển trạng thái sang Resolved và ghi log vào timeline.
/// </summary>
internal sealed class ResolveTicketUseCase(
    ITicketWriter writer,
    ISupportTeamMembershipReader membershipReader,
    ICurrentUser currentUser,
    IClock clock,
    INotificationPublisher? notificationPublisher = null,
    ITicketTransactionScope? transactionScope = null) : IResolveTicket
{
    public async Task<TicketDto> ExecuteAsync(ResolveTicketCommand command, CancellationToken cancellationToken = default)
    {
        var actorId = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(command);
        var isStaff = TicketPermissions.IsStaff(currentUser);
        if (!isStaff)
        {
            throw new UnauthorizedAccessException("Only an agent or admin can resolve this ticket.");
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
                throw new UnauthorizedAccessException("Chỉ kỹ thuật viên được phân công, Trưởng nhóm phụ trách hoặc Quản trị viên mới có quyền đánh dấu giải quyết phiếu.");
            }

            TicketCommandGuard.RequireCurrentRevision(writer, ticket, command.ExpectedRevision);

            var now = clock.UtcNow.UtcDateTime;
            TicketCommandGuard.ApplyRule(ticket, t => t.Resolve(now));

            var auditMessage = string.IsNullOrWhiteSpace(command.ResolutionNote)
                ? "Yêu cầu đã được đánh dấu giải quyết xong."
                : $"Yêu cầu đã được đánh dấu giải quyết xong. Giải pháp: {command.ResolutionNote.Trim()}";

            var saved = await TicketCommandGuard.SaveWithSystemAuditAsync(writer, ticket, actorId, auditMessage, now, cancellationToken);
            return saved;
            }, cancellationToken);
        await TicketNotificationHelper.SafeEnqueueAsync(
            notificationPublisher,
            TicketNotificationHelper.BuildStatusChangedForRequester(saved, TicketStatus.Resolved, actorId),
            cancellationToken);
        return saved;
}
}
