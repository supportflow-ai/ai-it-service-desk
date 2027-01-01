using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Presentation;

public static partial class KnowledgeEndpoints
{
    private static void MapKnowledgeAuthoring(RouteGroupBuilder group)
    {
        // POST /api/knowledge/articles: Tạo bản nháp bài viết mới (Agent/Admin)
        group.MapPost("/", async (
            [FromBody] CreateDraftArticleRequest request,
            ICreateDraftArticle createDraft,
            CancellationToken ct) =>
        {
            var res = await createDraft.ExecuteAsync(
                new CreateDraftArticleCommand(request.Title, request.Content, request.Tags, request.Visibility ?? ArticleVisibility.Public), ct);
            return Results.Created($"/api/knowledge/articles/{res.Id}", res);
        })
        .WithName("CreateDraftArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        // PUT /api/knowledge/articles/{id}/draft: Cập nhật bản nháp bài viết (Agent/Admin)
        group.MapPut("/{id:guid}/draft", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            [FromBody] UpdateDraftArticleRequest request,
            IUpdateDraftArticle updateDraft,
            CancellationToken ct) =>
        {
            var effectiveRevision = request.ExpectedRevision ?? expectedRevision;
            var res = await updateDraft.ExecuteAsync(
                new UpdateDraftArticleCommand(id, request.Title, request.Content, request.Tags, effectiveRevision, request.Visibility), ct);
            return Results.Ok(res);
        })
        .WithName("UpdateDraftArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<ArticleDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // DELETE /api/knowledge/articles/{id}: Xóa bài viết ở trạng thái nháp (Agent/Admin)
        group.MapDelete("/{id:guid}", async (
            Guid id,
            [FromQuery] uint? expectedRevision,
            IDeleteDraftArticle deleteDraft,
            CancellationToken ct) =>
        {
            await deleteDraft.ExecuteAsync(new DeleteDraftArticleCommand(id, expectedRevision), ct);
            return Results.NoContent();
        })
        .WithName("DeleteDraftArticle")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);
    }
}
