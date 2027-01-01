using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.Ports;

/// <summary>
/// Cổng truy vấn dữ liệu ticket do tầng Application làm chủ.
/// </summary>
public interface ITicketQueries
{
    /// <summary>Lấy danh sách vé có phân trang thuộc quyền sở hữu của một Requester.</summary>
    Task<PagedTicketResult> GetForRequesterAsync(Guid requesterId, int page, int pageSize, CancellationToken cancellationToken);

    Task<PagedTicketResult> GetForRequesterAsync(Guid requesterId, int page, int pageSize, string? query, int? status, CancellationToken cancellationToken);

    /// <summary>Lấy thông tin chi tiết một vé theo phạm vi quyền (TicketReadScope).</summary>
    Task<TicketDto?> GetByIdAsync(Guid id, TicketReadScope scope, CancellationToken cancellationToken);

    /// <summary>Truy vấn hàng đợi vé cho nhân viên hỗ trợ (Agent Queue) có lọc và phân trang.</summary>
    Task<PagedTicketResult> GetAgentQueueAsync(Guid currentUserId, TicketReadScope readScope, int? status, string? categoryId, string? scope, string? priority, bool sortByPriority, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Truy vấn hàng đợi vé cho nhân viên hỗ trợ (Agent Queue) có lọc SLA, evaluatedAt và phân trang.</summary>
    Task<PagedTicketResult> GetAgentQueueAsync(
        Guid currentUserId,
        TicketReadScope readScope,
        int? status,
        string? categoryId,
        string? scope,
        string? priority,
        bool sortByPriority,
        int page,
        int pageSize,
        string? slaStatus,
        DateTime? evaluatedAt,
        CancellationToken cancellationToken = default);

    Task<PagedTicketResult> GetAgentQueueAsync(
        Guid currentUserId,
        TicketReadScope readScope,
        int? status,
        string? categoryId,
        string? scope,
        string? priority,
        bool sortByPriority,
        int page,
        int pageSize,
        string? slaStatus,
        DateTime? evaluatedAt,
        string? query,
        Guid? teamId,
        Guid? assigneeId,
        CancellationToken cancellationToken = default);
}
