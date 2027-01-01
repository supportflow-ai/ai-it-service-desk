using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Application.Reading;

public record SearchKnowledgeQuery(
    string? Query = null,
    string? Tag = null,
    ArticleStatus? Status = null,
    int Page = 1,
    int PageSize = 10,
    ArticleVisibility? Visibility = null
);

public interface ISearchKnowledge
{
    Task<PagedArticleResult> ExecuteAsync(SearchKnowledgeQuery query, CancellationToken cancellationToken = default);
}

internal sealed class SearchKnowledgeUseCase(
    IKnowledgeQueries queries,
    ICurrentUser currentUser) : ISearchKnowledge
{
    public Task<PagedArticleResult> ExecuteAsync(SearchKnowledgeQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Query?.Length > 200)
            throw new ArgumentException("Search query cannot exceed 200 characters.", nameof(query));

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        // Cùng hợp đồng với Ticketing: vị trí bắt đầu (page - 1) * pageSize phải vừa kiểu int, nếu không trả 400
        // thay vì để phép nhân tràn số thành một offset nhỏ và trả nhầm trang đầu.
        if (((long)page - 1) * pageSize > int.MaxValue)
        {
            throw new ArgumentException("page quá lớn so với pageSize.");
        }

        if (query.Visibility.HasValue && !Enum.IsDefined(query.Visibility.Value))
        {
            throw new ArgumentException("Visibility is invalid.");
        }

        var scope = KnowledgePermissions.ReadScope(currentUser);
        var userId = AuthenticatedActor.RequireId(currentUser);
        if (scope is KnowledgeReadScope.Public)
        {
            if (query.Visibility == ArticleVisibility.Internal)
            {
                return Task.FromResult(new PagedArticleResult([], page, pageSize, 0, 0));
            }

            return queries.SearchPublishedAsync(query.Query, query.Tag, page, pageSize, cancellationToken, userId);
        }

        return queries.SearchStaffAsync(query.Query, query.Tag, query.Status, query.Visibility, scope, page, pageSize, cancellationToken);
    }
}
