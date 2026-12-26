using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Ports;

/// <summary>
/// Cổng lưu trữ và quản lý nhóm hỗ trợ và thành viên nhóm.
/// </summary>
public interface ISupportTeamStore
{
    Task<IReadOnlyList<SupportTeamSnapshot>> GetActiveTeamsAsync(CancellationToken cancellationToken = default);

    Task<SupportTeamSnapshot?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<bool> ExistsCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<uint> AddTeamAsync(SupportTeam team, CancellationToken cancellationToken = default);

    Task<uint> UpdateTeamAsync(SupportTeam team, uint? expectedRevision = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SupportTeamMember>> GetMembersAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<bool> ExistsMemberAsync(Guid teamId, Guid userId, CancellationToken cancellationToken = default);

    Task AddMemberAsync(SupportTeamMember member, CancellationToken cancellationToken = default);

    Task RemoveMemberAsync(Guid teamId, Guid userId, CancellationToken cancellationToken = default, bool requireNotLead = false);
}

public sealed record SupportTeamSnapshot(SupportTeam Team, uint Revision);
