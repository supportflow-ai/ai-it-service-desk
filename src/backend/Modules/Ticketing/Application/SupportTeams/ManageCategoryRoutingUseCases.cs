using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.SupportTeams;

public interface IGetCategoryRoutingRules
{
    Task<IReadOnlyList<CategoryRoutingRuleDto>> ExecuteAsync(CancellationToken cancellationToken = default);
}

internal sealed class GetCategoryRoutingRulesUseCase(ICategoryRoutingStore store, ICurrentUser currentUser) : IGetCategoryRoutingRules
{
    public Task<IReadOnlyList<CategoryRoutingRuleDto>> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsInRole(RoleNames.Agent) && !currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Only agents or admins can view category routing rules.");
        return store.GetAllAsync(cancellationToken);
    }
}

public interface IUpsertCategoryRoutingRule
{
    Task<CategoryRoutingRuleDto> ExecuteAsync(string categoryId, UpsertCategoryRoutingRuleRequest request, CancellationToken cancellationToken = default);
}

internal sealed class UpsertCategoryRoutingRuleUseCase(
    ICategoryRoutingStore routingStore,
    ISupportTeamStore supportTeamStore,
    ICurrentUser currentUser,
    IClock clock) : IUpsertCategoryRoutingRule
{
    public async Task<CategoryRoutingRuleDto> ExecuteAsync(
        string categoryId,
        UpsertCategoryRoutingRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Only admins can update category routing rules.");
        ArgumentNullException.ThrowIfNull(request);
        if (!TicketCategories.All.Contains(categoryId, StringComparer.Ordinal))
            throw new ArgumentException("Invalid ticket category.", nameof(categoryId));

        var team = await supportTeamStore.GetTeamByIdAsync(request.SupportTeamId, cancellationToken)
            ?? throw new KeyNotFoundException("Support team was not found.");
        if (!team.IsActive)
            throw new ArgumentException("Support team must be active.", nameof(request.SupportTeamId));

        var now = clock.UtcNow.UtcDateTime;
        await routingStore.UpsertAsync(categoryId, team.Id, request.IsActive, now, cancellationToken);
        return new CategoryRoutingRuleDto(categoryId, team.Id, team.Name, team.Code, request.IsActive, now);
    }
}

public interface IDeleteCategoryRoutingRule
{
    Task ExecuteAsync(string categoryId, CancellationToken cancellationToken = default);
}

internal sealed class DeleteCategoryRoutingRuleUseCase(ICategoryRoutingStore store, ICurrentUser currentUser) : IDeleteCategoryRoutingRule
{
    public async Task ExecuteAsync(string categoryId, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Only admins can delete category routing rules.");
        await store.DeleteAsync(categoryId, cancellationToken);
    }
}
