using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Idempotency;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Crud;

/// <summary>
/// Lệnh yêu cầu tạo mới một ticket hỗ trợ IT.
/// </summary>
/// <param name="Title">Tiêu đề ngắn gọn mô tả sự cố (tối đa 100 ký tự).</param>
/// <param name="Description">Nội dung chi tiết mô tả sự cố (tối thiểu 10 ký tự).</param>
/// <param name="CategoryId">Mã danh mục sự cố (thuộc TicketCategories.All).</param>
public record CreateTicketCommand(
    string Title,
    string Description,
    string CategoryId
);

/// <summary>
/// Hợp đồng use case tạo mới ticket.
/// </summary>
public interface ICreateTicket
{
    Task<TicketDto> ExecuteAsync(CreateTicketCommand command, string? idempotencyKey = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Xử lý nghiệp vụ tạo mới ticket:
/// - Xác thực danh tính người gửi (Requester).
/// - Khởi tạo thực thể Ticket với các ràng buộc nghiệp vụ Domain.
/// - Áp dụng cơ chế Idempotency chống gửi trùng lặp nếu có Idempotency-Key.
/// </summary>
internal sealed class CreateTicketUseCase(
    ITicketWriter writer,
    ICurrentUser currentUser,
    IClock clock,
    IUserDirectory userDirectory,
    ICategoryRoutingStore categoryRoutingStore,
    ISupportTeamMembershipReader? membershipReader = null,
    INotificationPublisher? notificationPublisher = null) : ICreateTicket
{
    public async Task<TicketDto> ExecuteAsync(CreateTicketCommand command, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        var requester = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(command);

        var now = clock.UtcNow.UtcDateTime;
        var departmentId = await userDirectory.FindDepartmentIdAsync(requester, cancellationToken);
        var initialSupportTeamId = await categoryRoutingStore.FindActiveTeamIdAsync(command.CategoryId, cancellationToken);
        var ticket = Ticket.Create(requester, command.Title, command.Description, command.CategoryId, now, departmentId, initialSupportTeamId);
        var targets = PrioritySlaTargets.GetFor(ticket.Priority ?? Priority.P3);
        ticket.InitializeSla(targets, now);

        var fingerprint = idempotencyKey is null ? null : CreateTicketFingerprint.Create(requester, idempotencyKey, command);

        var created = await writer.CreateAsync(ticket, fingerprint, cancellationToken);
        if (created.Id == ticket.Id && notificationPublisher is not null)
        {
            IReadOnlyList<Guid> teamMembers = [];
            try
            {
                if (membershipReader is not null && created.SupportTeamId is { } teamId)
                    teamMembers = await membershipReader.GetActiveMemberUserIdsAsync(teamId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                teamMembers = [];
            }

            var notifications = TicketNotificationHelper.BuildTicketCreated(created, teamMembers);
            await TicketNotificationHelper.SafeEnqueueAsync(notificationPublisher, notifications, cancellationToken);
        }

        if (created.AllowedActions is not null) return created;

        var allowedActions = await TicketPermissions.EvaluateAllowedActionsAsync(
            currentUser, created, requester, membershipReader, cancellationToken);
        return created with { AllowedActions = allowedActions };
    }
}
