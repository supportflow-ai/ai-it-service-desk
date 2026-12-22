namespace ServiceDesk.Modules.Notifications.Application.Contracts;

/// <summary>Thông tin một thông báo in-app trả về cho người dùng sở hữu.</summary>
public sealed record NotificationDto(
    Guid Id,
    string EventType,
    string Title,
    string Body,
    string? EntityType,
    Guid? EntityId,
    bool IsRead,
    DateTime? ReadAt,
    DateTime CreatedAt);

/// <summary>Kết quả phân trang thông báo kèm tổng số thông báo chưa đọc của người dùng.</summary>
public sealed record PagedNotificationsResult(
    IReadOnlyList<NotificationDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int UnreadCount);

/// <summary>Số lượng thông báo chưa đọc.</summary>
public sealed record UnreadCountResponse(int Count);

/// <summary>Kết quả đánh dấu đã đọc một thông báo.</summary>
public sealed record MarkNotificationReadResponse(Guid Id, bool IsRead);

/// <summary>Kết quả đánh dấu đã đọc toàn bộ thông báo của người dùng hiện tại.</summary>
public sealed record MarkAllReadResponse(int UpdatedCount);
