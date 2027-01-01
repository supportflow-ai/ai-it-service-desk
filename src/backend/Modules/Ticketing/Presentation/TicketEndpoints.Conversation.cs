using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Ticketing.Application.Conversation;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Presentation;

/// <summary>Request body gửi bình luận công khai.</summary>
public record AddCommentRequest(string Content);

/// <summary>Request body gửi ghi chú nội bộ.</summary>
public record AddInternalNoteRequest(string Content);

public static partial class TicketEndpoints
{
    /// <summary>Endpoint bình luận, ghi chú nội bộ và dòng thời gian.</summary>
    private static void MapTicketConversation(RouteGroupBuilder group)
    {
        // POST /api/tickets/{id}/comments: Gửi bình luận công khai
        group.MapPost("/{id:guid}/comments", async (
            Guid id,
            [FromHeader(Name = "Idempotency-Key")] string? key,
            [FromBody] AddCommentRequest request,
            [FromServices] IAddComment addComment,
            CancellationToken ct) =>
        {
            var comment = await addComment.ExecuteAsync(new(id, request.Content, ParseConversationKey(key)), ct);
            return Results.Created($"/api/tickets/{id}/comments/{comment.Id}", comment);
        })
        .WithName("AddTicketComment")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces(StatusCodes.Status409Conflict)
        .Produces<TimelineItemDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // POST /api/tickets/{id}/internal-notes: Gửi ghi chú nội bộ (chỉ Agent/Admin)
        group.MapPost("/{id:guid}/internal-notes", async (
            Guid id,
            [FromHeader(Name = "Idempotency-Key")] string? key,
            [FromBody] AddInternalNoteRequest request,
            [FromServices] IAddInternalNote addInternalNote,
            CancellationToken ct) =>
        {
            var note = await addInternalNote.ExecuteAsync(new(id, request.Content, ParseConversationKey(key)), ct);
            return Results.Created($"/api/tickets/{id}/internal-notes/{note.Id}", note);
        })
        .WithName("AddTicketInternalNote")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces(StatusCodes.Status409Conflict)
        .Produces<TimelineItemDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        // GET /api/tickets/{id}/timeline: Lấy dòng hoạt động & trao đổi
        group.MapGet("/{id:guid}/timeline", async (
            Guid id,
            [FromQuery] DateTime? beforeCreatedAt,
            [FromQuery] Guid? beforeId,
            [FromQuery] int? limit,
            [FromServices] IGetTicketTimeline getTicketTimeline,
            CancellationToken ct) =>
        {
            var timeline = await getTicketTimeline.ExecuteAsync(new(id, beforeCreatedAt, beforeId, limit), ct);
            return Results.Ok(timeline);
        })
        .WithName("GetTicketTimeline")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<IReadOnlyList<TimelineItemDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);
    }

    private static Guid? ParseConversationKey(string? value)
    {
        if (value is null) return null;
        if (!Guid.TryParseExact(value, "D", out var key) || key == Guid.Empty)
            throw new ArgumentException("Idempotency-Key must be a UUID.");
        return key;
    }
}
