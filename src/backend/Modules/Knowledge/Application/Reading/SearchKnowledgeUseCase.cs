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
    int PageSize = 10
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

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        // Cùng hợp đồng với Ticketing: vị trí bắt đầu (page - 1) * pageSize phải vừa kiểu int, nếu không trả 400
        // thay vì để phép nhân tràn số thành một offset nhỏ và trả nhầm trang đầu.
        if (((long)page - 1) * pageSize > int.MaxValue)
        {
            throw new ArgumentException("page quá lớn so với pageSize.");
        }

        var scope = KnowledgePermissions.ReadScope(currentUser);
        return scope is KnowledgeReadScope.Public
            ? queries.SearchPublishedAsync(query.Query, query.Tag, page, pageSize, cancellationToken)
            : queries.SearchStaffAsync(query.Query, query.Tag, query.Status, scope, page, pageSize, cancellationToken);
    }
}
