using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresCategoryRoutingStore(DbContext context) : ICategoryRoutingStore
{
    public Task<Guid?> FindActiveTeamIdAsync(string categoryId, CancellationToken cancellationToken = default) =>
        (from rule in context.Set<CategoryRoutingRule>().AsNoTracking()
         join team in context.Set<SupportTeam>().AsNoTracking() on rule.SupportTeamId equals team.Id
         where rule.CategoryId == categoryId && rule.IsActive && team.IsActive
         select (Guid?)team.Id).SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<CategoryRoutingRuleDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await (from rule in context.Set<CategoryRoutingRule>().AsNoTracking().OrderBy(rule => rule.CategoryId)
               join team in context.Set<SupportTeam>().AsNoTracking() on rule.SupportTeamId equals team.Id
               select new CategoryRoutingRuleDto(rule.CategoryId, team.Id, team.Name, team.Code, rule.IsActive, rule.UpdatedAt,
                   EF.Property<uint>(rule, "xmin")))
            .ToListAsync(cancellationToken);

    public async Task<CategoryRoutingRuleDto?> GetByCategoryIdAsync(string categoryId, CancellationToken cancellationToken = default)
    {
        var row = await context.Set<CategoryRoutingRule>().AsNoTracking()
            .Where(rule => rule.CategoryId == categoryId)
            .Select(rule => new { Rule = rule, Revision = EF.Property<uint>(rule, "xmin") })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        var team = await context.Set<SupportTeam>().AsNoTracking()
            .Where(team => team.Id == row.Rule.SupportTeamId).SingleOrDefaultAsync(cancellationToken);
        return team is null ? null : new CategoryRoutingRuleDto(row.Rule.CategoryId, team.Id, team.Name, team.Code,
            row.Rule.IsActive, row.Rule.UpdatedAt, row.Revision);
    }

    public async Task<CategoryRoutingRuleDto> UpsertAsync(string categoryId, Guid supportTeamId, bool isActive, DateTime updatedAt, CancellationToken cancellationToken = default, uint? expectedRevision = null)
    {
        if (expectedRevision is { } revision)
        {
            var connection = context.Database.GetDbConnection();
            await context.Database.OpenConnectionAsync(cancellationToken);
            CategoryRoutingRuleWriteRow? row;
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE public.category_routing_rules
                    SET support_team_id = @supportTeamId, is_active = @isActive, updated_at = @updatedAt
                    WHERE category_id = @categoryId AND xmin = CAST(@revision AS xid)
                    RETURNING category_id, support_team_id, is_active, updated_at, xmin::text::bigint
                    """;
                command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
                AddParameter(command, "supportTeamId", supportTeamId);
                AddParameter(command, "isActive", isActive);
                AddParameter(command, "updatedAt", updatedAt);
                AddParameter(command, "categoryId", categoryId);
                AddParameter(command, "revision", revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                row = await reader.ReadAsync(cancellationToken)
                    ? new CategoryRoutingRuleWriteRow(reader.GetString(0), reader.GetGuid(1), reader.GetBoolean(2), reader.GetDateTime(3), reader.GetInt64(4))
                    : null;
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
            if (row is null) throw new ServiceDesk.SharedKernel.Application.ConcurrencyConflictException();
            var team = await context.Set<SupportTeam>().AsNoTracking().SingleAsync(value => value.Id == row.SupportTeamId, cancellationToken);
            return new CategoryRoutingRuleDto(row.CategoryId, team.Id, team.Name, team.Code, row.IsActive, row.UpdatedAt, checked((uint)row.Revision));
        }

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.category_routing_rules (category_id, support_team_id, is_active, updated_at)
            VALUES ({categoryId}, {supportTeamId}, {isActive}, {updatedAt})
            ON CONFLICT (category_id) DO UPDATE SET
                support_team_id = EXCLUDED.support_team_id,
                is_active = EXCLUDED.is_active,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return (await GetByCategoryIdAsync(categoryId, cancellationToken))!;
    }

    public async Task DeleteAsync(string categoryId, CancellationToken cancellationToken = default) =>
        _ = await context.Set<CategoryRoutingRule>()
            .Where(rule => rule.CategoryId == categoryId)
            .ExecuteDeleteAsync(cancellationToken);

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

}

internal sealed record CategoryRoutingRuleWriteRow(
    string CategoryId,
    Guid SupportTeamId,
    bool IsActive,
    DateTime UpdatedAt,
    long Revision);
