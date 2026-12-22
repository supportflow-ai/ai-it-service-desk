using Microsoft.EntityFrameworkCore;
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
        await QueryRuleViews()
            .OrderBy(rule => rule.CategoryId)
            .ToListAsync(cancellationToken);

    public Task<CategoryRoutingRuleDto?> GetByCategoryIdAsync(string categoryId, CancellationToken cancellationToken = default) =>
        QueryRuleViews().SingleOrDefaultAsync(rule => rule.CategoryId == categoryId, cancellationToken);

    public Task UpsertAsync(string categoryId, Guid supportTeamId, bool isActive, DateTime updatedAt, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.category_routing_rules (category_id, support_team_id, is_active, updated_at)
            VALUES ({categoryId}, {supportTeamId}, {isActive}, {updatedAt})
            ON CONFLICT (category_id) DO UPDATE SET
                support_team_id = EXCLUDED.support_team_id,
                is_active = EXCLUDED.is_active,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);

    public async Task DeleteAsync(string categoryId, CancellationToken cancellationToken = default) =>
        _ = await context.Set<CategoryRoutingRule>()
            .Where(rule => rule.CategoryId == categoryId)
            .ExecuteDeleteAsync(cancellationToken);

    private IQueryable<CategoryRoutingRuleDto> QueryRuleViews() =>
        from rule in context.Set<CategoryRoutingRule>().AsNoTracking()
        join team in context.Set<SupportTeam>().AsNoTracking() on rule.SupportTeamId equals team.Id
        select new CategoryRoutingRuleDto(rule.CategoryId, team.Id, team.Name, team.Code, rule.IsActive, rule.UpdatedAt);
}
