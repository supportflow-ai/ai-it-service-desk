namespace ServiceDesk.Modules.Ticketing.Application.Contracts;

/// <summary>
/// Các thao tác khả dụng trên ticket theo ngữ cảnh người dùng hiện tại và trạng thái phiếu.
/// </summary>
public record TicketAllowedActionsDto(
    bool Claim,
    bool Resolve,
    bool Pend,
    bool Resume,
    bool Assign,
    bool Unassign,
    bool Transfer,
    bool Update,
    bool Reopen,
    bool Close,
    bool Cancel
);

/// <summary>
/// DTO chứa thông tin chi tiết của một ticket trả về cho client.
/// </summary>
public record TicketDto(
    Guid Id,
    string TicketNumber,
    string Title,
    string Description,
    string CategoryId,
    int Status,
    DateTime CreatedAt,
    Guid? RequesterDepartmentId = null,
    Guid RequesterId = default,
    Guid? AssignedToId = null,
    DateTime? AssignedAt = null,
    DateTime? UpdatedAt = null,
    uint Revision = 0,
    string? Priority = null,
    string? Impact = null,
    string? Urgency = null,
    SlaSummaryDto? Sla = null,
    Guid? SupportTeamId = null,
    TicketAllowedActionsDto? AllowedActions = null
);
