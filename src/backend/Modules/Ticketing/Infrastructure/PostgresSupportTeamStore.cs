using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data.Common;
using Npgsql;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.SupportTeams;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresSupportTeamStore(DbContext context) : ISupportTeamStore
{
    public async Task<IReadOnlyList<SupportTeamSnapshot>> GetActiveTeamsAsync(CancellationToken cancellationToken = default) =>
        await context.Set<SupportTeam>()
            .AsNoTracking()
            .Where(t => t.IsActive)
            .OrderBy(t => t.Name)
            .Select(t => new SupportTeamSnapshot(t, EF.Property<uint>(t, "xmin")))
            .ToListAsync(cancellationToken);

    public async Task<SupportTeamSnapshot?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        await context.Set<SupportTeam>().AsNoTracking()
            .Where(t => t.Id == teamId)
            .Select(t => new SupportTeamSnapshot(t, EF.Property<uint>(t, "xmin")))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> ExistsCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        var normalized = code.Trim().ToUpperInvariant();
        return await context.Set<SupportTeam>()
            .AnyAsync(t => t.Code == normalized, cancellationToken);
    }

    public async Task<uint> AddTeamAsync(SupportTeam team, CancellationToken cancellationToken = default)
    {
        context.Set<SupportTeam>().Add(team);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await context.Entry(team).ReloadAsync(cancellationToken);
            return context.Entry(team).Property<uint>("xmin").CurrentValue;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new SupportTeamConflictException("Mã nhóm hỗ trợ đã tồn tại.");
        }
    }

    public async Task<uint> UpdateTeamAsync(SupportTeam team, uint? expectedRevision = null, CancellationToken cancellationToken = default)
    {
        if (expectedRevision is { } revision)
        {
            var connection = context.Database.GetDbConnection();
            await context.Database.OpenConnectionAsync(cancellationToken);
            long? updatedRevision;
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "UPDATE public.support_teams SET name = @name, is_active = @isActive WHERE \"Id\" = @id AND xmin = CAST(@revision AS xid) RETURNING xmin::text::bigint";
                command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
                AddParameter(command, "name", team.Name);
                AddParameter(command, "isActive", team.IsActive);
                AddParameter(command, "id", team.Id);
                AddParameter(command, "revision", revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var result = await command.ExecuteScalarAsync(cancellationToken);
                updatedRevision = result is null or DBNull ? null : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
            if (updatedRevision is null)
            {
                if (!await context.Set<SupportTeam>().AsNoTracking().AnyAsync(t => t.Id == team.Id, cancellationToken))
                    throw new KeyNotFoundException("Không tìm thấy nhóm hỗ trợ.");
                throw new ServiceDesk.SharedKernel.Application.ConcurrencyConflictException();
            }
            return checked((uint)updatedRevision.Value);
        }
        var updated = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.support_teams SET name = {team.Name}, is_active = {team.IsActive}
            WHERE "Id" = {team.Id}
            """, cancellationToken);
        if (updated == 0)
            throw new KeyNotFoundException("Không tìm thấy nhóm hỗ trợ.");
        return await context.Set<SupportTeam>().AsNoTracking().Where(t => t.Id == team.Id)
            .Select(t => EF.Property<uint>(t, "xmin")).SingleAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SupportTeamMember>> GetMembersAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        await context.Set<SupportTeamMember>()
            .AsNoTracking()
            .Where(m => m.TeamId == teamId)
            .ToListAsync(cancellationToken);

    public async Task<bool> ExistsMemberAsync(Guid teamId, Guid userId, CancellationToken cancellationToken = default) =>
        await context.Set<SupportTeamMember>()
            .AnyAsync(m => m.TeamId == teamId && m.UserId == userId, cancellationToken);

    public async Task AddMemberAsync(SupportTeamMember member, CancellationToken cancellationToken = default)
    {
        context.Set<SupportTeamMember>().Add(member);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new TeamMemberConflictException("Người dùng đã là thành viên của nhóm hỗ trợ này.");
        }
    }

    public async Task RemoveMemberAsync(Guid teamId, Guid userId, CancellationToken cancellationToken = default, bool requireNotLead = false)
    {
        var query = context.Set<SupportTeamMember>().Where(m => m.TeamId == teamId && m.UserId == userId);
        if (requireNotLead) query = query.Where(m => !m.IsLead);
        var deleted = await query.ExecuteDeleteAsync(cancellationToken);
        if (requireNotLead && deleted == 0)
            throw new UnauthorizedAccessException("Team Lead không được gỡ Admin hoặc Team Lead khác.");
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
