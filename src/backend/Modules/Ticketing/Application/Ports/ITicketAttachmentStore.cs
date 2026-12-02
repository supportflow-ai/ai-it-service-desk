using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Ports;

/// <summary>
/// Cổng lưu trữ và truy vấn metadata tệp đính kèm thuộc ticket.
/// </summary>
public interface ITicketAttachmentStore
{
    Task CreateUploadGrantAsync(AttachmentUploadGrant upload, CancellationToken cancellationToken = default);
    Task<AttachmentUploadGrant?> GetUploadGrantAsync(Guid ticketId, string storageKey, Guid actor, CancellationToken cancellationToken = default);
    Task<TicketAttachmentDto?> GetByIdAsync(Guid attachmentId, CancellationToken cancellationToken = default);
    Task<AttachmentUploadGrant> ReserveConfirmationAsync(Guid uploadId, Guid attemptId, CancellationToken cancellationToken = default);
    Task ReleaseConfirmationAsync(Guid uploadId, Guid attemptId, CancellationToken cancellationToken = default);
    Task<TicketAttachmentDto> ConfirmAsync(Guid uploadId, TicketAttachment attachment, DateTime now, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TicketAttachmentDto>> GetForTicketAsync(Guid ticketId, CancellationToken cancellationToken = default);
    Task<TicketAttachmentDto?> GetByStorageKeyAsync(Guid ticketId, string storageKey, CancellationToken cancellationToken = default);
    Task<string?> DeleteAsync(Guid ticketId, Guid attachmentId, CancellationToken cancellationToken = default);
}
