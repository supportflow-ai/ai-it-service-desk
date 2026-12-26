using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.SupportTeams;

public record RemoveTeamMemberCommand(Guid TeamId, Guid UserId);

public interface IRemoveTeamMember
{
    Task ExecuteAsync(RemoveTeamMemberCommand command, CancellationToken cancellationToken = default);
}

internal sealed class RemoveTeamMemberUseCase(
    ISupportTeamStore store,
    ISupportTeamMembershipReader membershipReader,
    IUserDirectory userDirectory,
    ICurrentUser currentUser) : IRemoveTeamMember
{
    public async Task ExecuteAsync(RemoveTeamMemberCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var actorId = TicketActor.RequireId(currentUser);
        var isAdmin = TicketPermissions.IsAdmin(currentUser);
        var isStaffLead = TicketPermissions.IsStaff(currentUser)
            && await membershipReader.IsLeadAsync(command.TeamId, actorId, cancellationToken);

        if (!isAdmin && !isStaffLead)
        {
            throw new UnauthorizedAccessException("Chỉ Quản trị viên (Admin) hoặc Trưởng nhóm (Team Lead) mới có quyền xóa thành viên khỏi nhóm.");
        }

        var team = (await store.GetTeamByIdAsync(command.TeamId, cancellationToken))?.Team;
        if (team is null)
        {
            throw new KeyNotFoundException("Nhóm hỗ trợ không tồn tại.");
        }

        var exists = await store.ExistsMemberAsync(command.TeamId, command.UserId, cancellationToken);
        if (!exists)
        {
            throw new KeyNotFoundException("Thành viên không tồn tại trong nhóm hỗ trợ này.");
        }

        if (!isAdmin)
        {
            var isAdminTarget = await userDirectory.IsInAnyRoleAsync(command.UserId, [RoleNames.Admin], cancellationToken);
            var activeLeads = await membershipReader.GetActiveLeadUserIdsAsync(command.TeamId, cancellationToken);
            if (isAdminTarget || activeLeads.Contains(command.UserId))
                throw new UnauthorizedAccessException("Team Lead không được gỡ Admin, Team Lead khác hoặc Team Lead cuối cùng của đội.");
        }

        await store.RemoveMemberAsync(command.TeamId, command.UserId, cancellationToken, requireNotLead: !isAdmin);
    }
}
