using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Knowledge.Application.Reading;

public record GetArticleVersionsQuery(Guid ArticleId);

public interface IGetArticleVersions
{
    Task<IReadOnlyList<ArticleVersionDto>> ExecuteAsync(GetArticleVersionsQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetArticleVersionsUseCase(
    IKnowledgeQueries queries,
    ICurrentUser currentUser) : IGetArticleVersions
{
    public Task<IReadOnlyList<ArticleVersionDto>> ExecuteAsync(GetArticleVersionsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return queries.GetVersionsAsync(query.ArticleId, KnowledgePermissions.ReadScope(currentUser), cancellationToken);
    }
}
