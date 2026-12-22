using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Presentation;

public static partial class KnowledgeEndpoints
{
    private static void MapKnowledgeLifecycle(RouteGroupBuilder group)
    {
        // POST /api/knowledge/articles/{id}/publish: Xuất bản bài viết từ bản nháp (Agent/Admin)
        group.MapPost("/{id:guid}/publish", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            [FromBody] PublishArticleRequest? request,
            IPublishArticle publishArticle,
            CancellationToken ct) =>
        {
            var effectiveRevision = request?.ExpectedRevision ?? expectedRevision;
            var res = await publishArticle.ExecuteAsync(new PublishArticleCommand(id, effectiveRevision), ct);
            return Results.Ok(res);
        })
        .WithName("PublishArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // POST /api/knowledge/articles/{id}/republish: Tái xuất bản bài viết đã xuất bản (Agent/Admin)
        group.MapPost("/{id:guid}/republish", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            [FromBody] RepublishArticleRequest request,
            IRepublishArticle republishArticle,
            CancellationToken ct) =>
        {
            var effectiveRevision = request.ExpectedRevision ?? expectedRevision;
            var res = await republishArticle.ExecuteAsync(
                new RepublishArticleCommand(id, request.Title, request.Content, request.Tags, effectiveRevision, request.Visibility), ct);
            return Results.Ok(res);
        })
        .WithName("RepublishArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // POST /api/knowledge/articles/{id}/archive: Lưu trữ bài viết (Agent/Admin)
        group.MapPost("/{id:guid}/archive", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            [FromBody] ArchiveArticleRequest? request,
            IArchiveArticle archiveArticle,
            CancellationToken ct) =>
        {
            var effectiveRevision = request?.ExpectedRevision ?? expectedRevision;
            var res = await archiveArticle.ExecuteAsync(new ArchiveArticleCommand(id, effectiveRevision), ct);
            return Results.Ok(res);
        })
        .WithName("ArchiveArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // POST /api/knowledge/articles/{id}/unarchive: Khôi phục bài viết lưu trữ về bản nháp (Agent/Admin)
        group.MapPost("/{id:guid}/unarchive", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            [FromBody] UnarchiveArticleRequest? request,
            IUnarchiveArticle unarchiveArticle,
            CancellationToken ct) =>
        {
            var effectiveRevision = request?.ExpectedRevision ?? expectedRevision;
            var res = await unarchiveArticle.ExecuteAsync(new UnarchiveArticleCommand(id, effectiveRevision), ct);
            return Results.Ok(res);
        })
        .WithName("UnarchiveArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);
    }
}
