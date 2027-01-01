using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Reading;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.Knowledge.Presentation;

public static partial class KnowledgeEndpoints
{
    private static void MapKnowledgeReading(RouteGroupBuilder group, IEndpointRouteBuilder app)
    {
        group.MapPut("/{id:guid}/vote", async (
            Guid id,
            [FromBody] ArticleVoteRequest request,
            IVoteArticle voteArticle,
            CancellationToken ct) =>
        {
            var summary = await voteArticle.ExecuteAsync(id, request.IsHelpful, ct);
            return summary is null ? Results.NotFound() : Results.Ok(summary);
        })
        .WithName("VoteKnowledgeArticle")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<ArticleVoteSummaryDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}/vote", async (
            Guid id,
            IRemoveArticleVote removeArticleVote,
            CancellationToken ct) =>
        {
            var summary = await removeArticleVote.ExecuteAsync(id, ct);
            return summary is null ? Results.NotFound() : Results.Ok(summary);
        })
        .WithName("RemoveKnowledgeArticleVote")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<ArticleVoteSummaryDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        // GET /api/knowledge/articles/{id}: Chi tiết bài viết tri thức (Requester/Agent/Admin)
        group.MapGet("/{id:guid}", async (
            Guid id,
            IGetArticleDetail getArticleDetail,
            CancellationToken ct) =>
        {
            var res = await getArticleDetail.ExecuteAsync(new GetArticleDetailQuery(id), ct);
            if (res == null)
            {
                return Results.NotFound(new { error = "Không tìm thấy bài viết." });
            }
            return Results.Ok(res);
        })
        .WithName("GetArticleDetail")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // GET /api/knowledge/articles/{id}/versions: Lấy lịch sử phiên bản của bài viết (Requester/Agent/Admin)
        group.MapGet("/{id:guid}/versions", async (
            Guid id,
            IGetArticleVersions getArticleVersions,
            CancellationToken ct) =>
        {
            var versions = await getArticleVersions.ExecuteAsync(new GetArticleVersionsQuery(id), ct);
            return Results.Ok(versions);
        })
        .WithName("GetArticleVersions")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<IReadOnlyList<ArticleVersionDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized);

        // GET /api/knowledge/articles/search: Tìm kiếm bài viết tri thức (Requester/Agent/Admin)
        group.MapGet("/search", async (
            [FromQuery] string? query,
            [FromQuery] string? tag,
            [FromQuery] ArticleStatus? status,
            [FromQuery] ArticleVisibility? visibility,
            ISearchKnowledge searchKnowledge,
            CancellationToken ct,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 10) =>
        {
            var res = await searchKnowledge.ExecuteAsync(new SearchKnowledgeQuery(query, tag, status, page, pageSize, visibility), ct);
            return Results.Ok(res);
        })
        .WithName("SearchKnowledgeArticles")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<PagedArticleResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized);

        // GET /api/knowledge/articles: Danh sách / tìm kiếm bài viết tri thức (alias)
        group.MapGet("/", async (
            [FromQuery] string? query,
            [FromQuery] string? tag,
            [FromQuery] ArticleStatus? status,
            [FromQuery] ArticleVisibility? visibility,
            ISearchKnowledge searchKnowledge,
            CancellationToken ct,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 10) =>
        {
            var res = await searchKnowledge.ExecuteAsync(new SearchKnowledgeQuery(query, tag, status, page, pageSize, visibility), ct);
            return Results.Ok(res);
        })
        .WithName("ListKnowledgeArticles")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<PagedArticleResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized);

        // GET /api/knowledge/tags: Lấy danh sách tags phổ biến kèm số lượng bài viết (Requester/Agent/Admin)
        app.MapGet("/api/knowledge/tags", async (
            IGetKnowledgeTags getKnowledgeTags,
            CancellationToken ct) =>
        {
            var tags = await getKnowledgeTags.ExecuteAsync(new GetKnowledgeTagsQuery(), ct);
            return Results.Ok(tags);
        })
        .WithTags("Knowledge")
        .WithName("GetKnowledgeTags")
        .AddEndpointFilter<ApiErrorFilter>()
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<IReadOnlyList<TagSummaryDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized);
    }
}
