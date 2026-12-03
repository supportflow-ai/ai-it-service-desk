using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Ticketing.Application.ConfirmAttachmentUpload;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.GenerateAttachmentUploadUrl;
using ServiceDesk.Modules.Ticketing.Application.GetAttachmentDownloadUrl;
using ServiceDesk.Modules.Ticketing.Application.GetTicketAttachments;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Presentation;

public static partial class TicketEndpoints
{
    /// <summary>Endpoint tệp đính kèm.</summary>
    private static void MapTicketAttachments(RouteGroupBuilder group)
    {
        // POST /api/tickets/{id}/attachments/upload-url: Sinh pre-signed URL tải tệp đính kèm
        group.MapPost("/{id:guid}/attachments/upload-url", async (
            Guid id,
            [FromBody] GenerateUploadUrlRequest request,
            [FromServices] IGenerateAttachmentUploadUrl generateUploadUrl,
            CancellationToken ct) =>
        {
            var result = await generateUploadUrl.ExecuteAsync(new(id, request), ct);
            return Results.Ok(result);
        })
        .WithName("GenerateAttachmentUploadUrl")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<UploadUrlResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status503ServiceUnavailable)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // GET /api/tickets/{id}/attachments/download-url: Sinh pre-signed URL tải xuống
        group.MapGet("/{id:guid}/attachments/download-url", async (
            Guid id,
            string storageKey,
            [FromServices] IGetAttachmentDownloadUrl getDownloadUrl,
            CancellationToken ct) =>
        {
            var result = await getDownloadUrl.ExecuteAsync(new(id, storageKey), ct);
            return Results.Ok(result);
        })
        .WithName("GetAttachmentDownloadUrl")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<DownloadUrlResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status503ServiceUnavailable)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // POST /api/tickets/{id}/attachments/confirm: Lưu metadata sau khi upload thành công
        group.MapPost("/{id:guid}/attachments/confirm", async (
            Guid id,
            [FromBody] ConfirmAttachmentUploadRequest request,
            [FromServices] IConfirmAttachmentUpload confirmUpload,
            CancellationToken ct) =>
        {
            var result = await confirmUpload.ExecuteAsync(new(id, request), ct);
            return Results.Created($"/api/tickets/{id}/attachments/{result.Id}", result);
        })
        .WithName("ConfirmAttachmentUpload")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<TicketAttachmentDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // GET /api/tickets/{id}/attachments: Lấy danh sách tệp đính kèm của ticket
        group.MapGet("/{id:guid}/attachments", async (
            Guid id,
            [FromServices] IGetTicketAttachments getAttachments,
            CancellationToken ct) =>
        {
            var attachments = await getAttachments.ExecuteAsync(new(id), ct);
            return Results.Ok(attachments);
        })
        .WithName("GetTicketAttachments")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces<IReadOnlyList<TicketAttachmentDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // DELETE /api/tickets/{id}/attachments/{attachmentId}: Gỡ tệp đính kèm (người tải lên hoặc Admin, khi phiếu còn mở)
        group.MapDelete("/{id:guid}/attachments/{attachmentId:guid}", async (
            Guid id,
            Guid attachmentId,
            [FromServices] Application.DeleteAttachment.IDeleteTicketAttachment deleteAttachment,
            CancellationToken ct) =>
        {
            await deleteAttachment.ExecuteAsync(new(id, attachmentId), ct);
            return Results.NoContent();
        })
        .WithName("DeleteTicketAttachment")
        .WithDescription("204 xác nhận metadata tệp đã bị xóa. Object có thể còn khi thao tác xóa khỏi storage thất bại. URL tải đã cấp vẫn theo TTL.")
        .RequireAuthorization(PolicyNames.RequireRequester)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);
    }
}
