using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.DeleteAttachment;

public sealed record DeleteTicketAttachmentCommand(Guid TicketId, Guid AttachmentId);

public interface IDeleteTicketAttachment
{
    Task ExecuteAsync(DeleteTicketAttachmentCommand command, CancellationToken cancellationToken = default);
}

internal sealed class DeleteTicketAttachmentUseCase(
    ITicketQueries ticketQueries,
    ITicketAttachmentStore attachmentStore,
    IObjectStorageService objectStorage,
    ICurrentUser currentUser,
    ILogger<DeleteTicketAttachmentUseCase>? logger = null) : IDeleteTicketAttachment
{
    public async Task ExecuteAsync(DeleteTicketAttachmentCommand command, CancellationToken cancellationToken = default)
    {
        var actorId = AuthenticatedActor.RequireId(currentUser);
        if (command.TicketId == Guid.Empty || command.AttachmentId == Guid.Empty)
            throw new ArgumentException("TicketId và AttachmentId là bắt buộc.");

        TicketReadScope scope = currentUser.IsInRole(RoleNames.Admin)
            ? new TicketReadScope.AllTickets()
            : currentUser.IsInRole(RoleNames.Agent)
                ? new TicketReadScope.AgentTickets(actorId, includeOwnTickets: true)
                : new TicketReadScope.OwnTickets(actorId);
        var ticket = await ticketQueries.GetByIdAsync(command.TicketId, scope, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy vé hỗ trợ có mã {command.TicketId}.");

        var existing = await attachmentStore.GetByIdAsync(command.AttachmentId, cancellationToken);
        if (existing is null || existing.TicketId != ticket.Id)
            throw new KeyNotFoundException($"Không tìm thấy tệp đính kèm có mã {command.AttachmentId}.");

        var isAdmin = currentUser.IsInRole(RoleNames.Admin);
        if (!isAdmin && existing.UploadedBy != actorId)
            throw new UnauthorizedAccessException("Chỉ người tải lên hoặc quản trị viên mới có quyền xóa tệp đính kèm.");

        var storageKey = await attachmentStore.DeleteAsync(ticket.Id, command.AttachmentId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy tệp đính kèm có mã {command.AttachmentId}.");

        try
        {
            await objectStorage.DeleteAsync(objectStorage.DefaultBucket, storageKey, cancellationToken);
        }
        catch (Exception ex)
        {
            // DB đã xóa sạch; nếu storage lỗi tạm thời, AttachmentReconciliationWorker sẽ dọn object mồ côi.
            logger?.LogWarning(
                ex,
                "Không thể xóa tệp đính kèm {StorageKey} trên object storage sau khi đã xóa khỏi DB; AttachmentReconciliationWorker sẽ dọn sau.",
                storageKey);
        }
    }
}
