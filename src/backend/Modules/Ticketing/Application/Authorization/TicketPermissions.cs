using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.Authorization;

/// <summary>
/// Quy tắc quyền dùng chung của Ticketing; gom các phép kiểm vai trò lặp lại trong use case
/// để ma trận quyền đọc được ở một chỗ.
/// </summary>
internal static class TicketPermissions
{
    /// <summary>Agent hoặc Admin: có thể dùng các chức năng dành cho nhân viên hỗ trợ.</summary>
    public static bool IsStaff(ICurrentUser currentUser) =>
        currentUser.IsInRole(RoleNames.Agent) || currentUser.IsInRole(RoleNames.Admin);

    /// <summary>Admin: được thao tác thay chủ sở hữu và tiếp nhận ticket đã phân công cho người khác.</summary>
    public static bool IsAdmin(ICurrentUser currentUser) => currentUser.IsInRole(RoleNames.Admin);

    public static TicketReadScope ReadScopeFor(ICurrentUser currentUser, Guid actorId, bool includeOwner = false)
    {
        if (IsAdmin(currentUser)) return new TicketReadScope.AllTickets();
        if (currentUser.IsInRole(RoleNames.Agent))
            return new TicketReadScope.AgentTickets(actorId, includeOwner);
        return new TicketReadScope.OwnTickets(actorId);
    }

    public static TicketReadScope OwnerScopeFor(ICurrentUser currentUser, Guid actorId) =>
        IsAdmin(currentUser) ? new TicketReadScope.AllTickets() : new TicketReadScope.OwnTickets(actorId);

    /// <summary>Chủ sở hữu ticket hoặc Admin: được cập nhật, mở lại, đóng, hủy ticket.</summary>
    /// <summary>Vai trò hiển thị cạnh bình luận: lấy vai trò cao nhất, không phụ thuộc thứ tự claim.</summary>
    public static string DisplayRoleFor(ICurrentUser currentUser) =>
        IsAdmin(currentUser) ? RoleNames.Admin
        : currentUser.IsInRole(RoleNames.Agent) ? RoleNames.Agent
        : RoleNames.Requester;

    /// <summary>Người được điều phối nhóm/phân công trên phiếu: Admin hoặc Trưởng nhóm phụ trách.</summary>
    public static async Task<bool> CanManageTeamAsync(
        ICurrentUser currentUser,
        Guid? supportTeamId,
        Guid actorId,
        ISupportTeamMembershipReader membershipReader,
        CancellationToken cancellationToken) =>
        IsAdmin(currentUser) ||
        (supportTeamId is { } teamId && await membershipReader.IsLeadAsync(teamId, actorId, cancellationToken));

    /// <summary>Người được thao tác trên phiếu đang xử lý: Admin, người được phân công hoặc Trưởng nhóm phụ trách.</summary>
    public static async Task<bool> CanHandleAsync(
        ICurrentUser currentUser,
        Ticket ticket,
        Guid actorId,
        ISupportTeamMembershipReader membershipReader,
        CancellationToken cancellationToken) =>
        ticket.AssignedToId == actorId ||
        await CanManageTeamAsync(currentUser, ticket.SupportTeamId, actorId, membershipReader, cancellationToken);

    public static bool CanActAsOwner(Ticket ticket, Guid actorId, ICurrentUser currentUser) =>
        ticket.IsOwnedBy(actorId) || IsAdmin(currentUser);

    /// <summary>
    /// Tính ma trận hành động khả dụng của người gọi hiện tại trên phiếu, kết hợp quy tắc vai trò/nhóm với trạng thái phiếu.
    /// </summary>
    public static async Task<TicketAllowedActionsDto> EvaluateAllowedActionsAsync(
        ICurrentUser currentUser,
        TicketDto ticket,
        Guid actorId,
        ISupportTeamMembershipReader? membershipReader,
        CancellationToken cancellationToken)
    {
        var isStaff = IsStaff(currentUser);
        var isAdmin = IsAdmin(currentUser);
        var canActAsOwner = ticket.RequesterId == actorId || isAdmin;
        var status = (TicketStatus)ticket.Status;
        var isEnded = status is TicketStatus.Resolved or TicketStatus.Closed or TicketStatus.Cancelled;

        var isTeamLead = isStaff && !isAdmin && !isEnded && membershipReader is not null && ticket.SupportTeamId is { } teamId &&
            await membershipReader.IsLeadAsync(teamId, actorId, cancellationToken);

        var canManageTeam = isAdmin || isTeamLead;
        var canHandle = canManageTeam || ticket.AssignedToId == actorId;
        var canClaim = false;
        if (isStaff)
        {
            if (status == TicketStatus.Submitted)
            {
                canClaim = isAdmin || ticket.AssignedToId == actorId || isTeamLead ||
                    (ticket.RequesterId != actorId
                        ? ticket.SupportTeamId.HasValue
                        : membershipReader is not null && ticket.SupportTeamId is { } claimTeamId &&
                          await membershipReader.IsMemberAsync(claimTeamId, actorId, cancellationToken));
            }
            else if (status == TicketStatus.Assigned)
            {
                canClaim = ticket.AssignedToId == actorId || isAdmin;
            }
        }

        return new TicketAllowedActionsDto(
            Claim: canClaim,
            Resolve: isStaff && (status is TicketStatus.InProgress or TicketStatus.PendingExternal) && canHandle,
            Pend: isStaff && status == TicketStatus.InProgress && canHandle,
            Resume: isStaff && (status is TicketStatus.PendingUser or TicketStatus.PendingExternal) && canHandle,
            Assign: isStaff && !isEnded && canManageTeam,
            Unassign: isStaff && status == TicketStatus.Assigned && ticket.AssignedToId.HasValue && canManageTeam,
            Transfer: isStaff && !isEnded && canManageTeam,
            Update: canActAsOwner && status == TicketStatus.Submitted,
            Reopen: canActAsOwner && status == TicketStatus.Resolved,
            Close: canActAsOwner && status == TicketStatus.Resolved,
            Cancel: canActAsOwner && status == TicketStatus.Submitted);
    }
}
