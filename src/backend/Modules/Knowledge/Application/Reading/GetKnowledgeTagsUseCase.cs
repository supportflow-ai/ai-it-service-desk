using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;

namespace ServiceDesk.Modules.Knowledge.Application.Reading;

public record GetKnowledgeTagsQuery();

public interface IGetKnowledgeTags
{
    Task<IReadOnlyList<TagSummaryDto>> ExecuteAsync(GetKnowledgeTagsQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetKnowledgeTagsUseCase(IKnowledgeQueries queries, ICurrentUser currentUser) : IGetKnowledgeTags
{
    public Task<IReadOnlyList<TagSummaryDto>> ExecuteAsync(GetKnowledgeTagsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        _ = AuthenticatedActor.RequireId(currentUser);
        return queries.GetTagsAsync(cancellationToken);
    }
}
