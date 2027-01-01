using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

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
        var scope = KnowledgePermissions.ReadScope(currentUser);
        return queries.GetTagsAsync(scope, cancellationToken);
    }
}
