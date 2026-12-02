using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.GetSlaPolicies;

public sealed record SlaPolicyDto(string Priority, int FirstResponseMinutes, int ResolutionMinutes);

public interface IGetSlaPolicies
{
    Task<IReadOnlyList<SlaPolicyDto>> ExecuteAsync(CancellationToken cancellationToken = default);
}

internal sealed class GetSlaPoliciesUseCase(ICurrentUser currentUser) : IGetSlaPolicies
{
    private static readonly Priority[] OrderedPriorities = [Priority.P1, Priority.P2, Priority.P3, Priority.P4];

    public Task<IReadOnlyList<SlaPolicyDto>> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);
        IReadOnlyList<SlaPolicyDto> result = OrderedPriorities
            .Select(priority =>
            {
                var target = PrioritySlaTargets.GetFor(priority);
                return new SlaPolicyDto(priority.ToString(), target.FirstResponseMinutes, target.ResolutionMinutes);
            })
            .ToArray();
        return Task.FromResult(result);
    }
}
