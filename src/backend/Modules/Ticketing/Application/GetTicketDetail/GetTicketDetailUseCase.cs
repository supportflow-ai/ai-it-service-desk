using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.GetTicketDetail;

/// <summary>Truy vấn thông tin chi tiết của một ticket theo Id.</summary>
public sealed record GetTicketDetailQuery(Guid Id);

/// <summary>Hợp đồng use case lấy chi tiết ticket.</summary>
public interface IGetTicketDetail
{
    Task<TicketDto?> ExecuteAsync(GetTicketDetailQuery query, CancellationToken cancellationToken = default);
}

/// <summary>
/// Xử lý lấy chi tiết ticket theo phạm vi quyền (Scope):
/// - Requester: Chỉ đọc được ticket do chính mình tạo (nếu xem vé người khác -> trả về null / 404).
/// - Agent: Đọc phiếu của nhóm đang hoạt động hoặc được phân công trực tiếp.
/// - Admin: Đọc phiếu trên toàn bộ hệ thống.
/// </summary>
internal sealed class GetTicketDetailUseCase(
    ITicketQueries queries,
    ICurrentUser currentUser,
    ISupportTeamMembershipReader membershipReader) : IGetTicketDetail
{
    public async Task<TicketDto?> ExecuteAsync(GetTicketDetailQuery query, CancellationToken cancellationToken = default)
    {
        var requester = TicketActor.RequireId(currentUser);
        ArgumentNullException.ThrowIfNull(query);
        var scope = TicketPermissions.ReadScopeFor(currentUser, requester, includeOwner: true);
        var ticket = await queries.GetByIdAsync(query.Id, scope, cancellationToken);
        if (ticket is null) return null;

        var allowedActions = await TicketPermissions.EvaluateAllowedActionsAsync(
            currentUser, ticket, requester, membershipReader, cancellationToken);
        return ticket with { AllowedActions = allowedActions };
    }
}
