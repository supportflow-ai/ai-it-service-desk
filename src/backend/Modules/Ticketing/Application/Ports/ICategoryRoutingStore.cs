using ServiceDesk.Modules.Ticketing.Application.Contracts;

namespace ServiceDesk.Modules.Ticketing.Application.Ports;

public interface ICategoryRoutingStore
{
    Task<Guid?> FindActiveTeamIdAsync(string categoryId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CategoryRoutingRuleDto>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<CategoryRoutingRuleDto?> GetByCategoryIdAsync(string categoryId, CancellationToken cancellationToken = default);

    Task<CategoryRoutingRuleDto> UpsertAsync(string categoryId, Guid supportTeamId, bool isActive, DateTime updatedAt, CancellationToken cancellationToken = default, uint? expectedRevision = null);

    Task DeleteAsync(string categoryId, CancellationToken cancellationToken = default);
}
