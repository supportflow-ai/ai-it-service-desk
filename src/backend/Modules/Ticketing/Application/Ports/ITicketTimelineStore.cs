using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Application.Ports;

/// <summary>
/// Cổng lưu trữ và truy vấn dòng sự kiện trao đổi (Comment / Internal Note / Timeline).
/// </summary>
public interface ITicketTimelineStore
{
    Task<TimelineItemDto> ExecuteScopedAsync(ITicketWriter writer, Guid ticketId, TicketReadScope scope,
        Func<Ticket, Task<TimelineItemDto>> write, CancellationToken cancellationToken = default);

    Task<TimelineItemDto> ExecuteOnceAsync(Guid ticketId, Guid actorId, TicketReadScope scope,
        bool isInternal, Guid key, string content, Func<Ticket, Task<TimelineItemDto>> write, CancellationToken ct);

    /// <summary>Lưu ghi chú nội bộ (được phép cả khi ticket đã kết thúc).</summary>
    Task<TimelineItemDto> AddAsync(TicketComment comment, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lưu bình luận công khai chỉ khi ticket chưa đóng hoặc hủy, kiểm trạng thái và ghi trong cùng giao dịch có khóa
    /// dòng ticket: lệnh đóng/hủy commit trước thì bị phát hiện, chạy sau thì phải chờ.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Ticket không tồn tại.</exception>
    /// <exception cref="ArgumentException">Ticket đã đóng hoặc hủy.</exception>
    Task<TimelineItemDto> AddToOpenTicketAsync(TicketComment comment, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lưu bình luận công khai kèm cập nhật ticket và audit hệ thống nguyên tử trong cùng giao dịch có khóa dòng ticket.
    /// </summary>
    Task<TimelineItemDto> AddToOpenTicketAsync(
        TicketComment comment,
        Ticket? ticket,
        TicketComment? systemAudit,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TimelineItemDto>> GetForTicketAsync(Guid ticketId, bool includeInternal, CancellationToken cancellationToken = default,
        DateTime? beforeCreatedAt = null, Guid? beforeId = null, int? limit = null);

    /// <summary>
    /// Tìm bình luận hoặc ghi chú trùng lặp gần nhất của cùng tác giả trên cùng vé trong khoảng thời gian chỉ định (BIZ-02).
    /// </summary>
    Task<TimelineItemDto?> FindRecentDuplicateAsync(
        Guid ticketId,
        Guid authorId,
        string content,
        bool isInternal,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default);
}
