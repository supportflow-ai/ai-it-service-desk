using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Application.Reading;

public record GetArticleDetailQuery(Guid Id);

public interface IGetArticleDetail
{
    Task<ArticleDto?> ExecuteAsync(GetArticleDetailQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetArticleDetailUseCase(
    IKnowledgeQueries queries,
    ICurrentUser currentUser) : IGetArticleDetail
{
    public Task<ArticleDto?> ExecuteAsync(GetArticleDetailQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        return queries.GetByIdAsync(query.Id, KnowledgePermissions.ReadScope(currentUser), cancellationToken);
    }
}
