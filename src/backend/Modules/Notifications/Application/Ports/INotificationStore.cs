using ServiceDesk.Modules.Notifications.Application.Contracts;

namespace ServiceDesk.Modules.Notifications.Application.Ports;

/// <summary>Cổng truy vấn và cập nhật trạng thái đọc của thông báo in-app theo từng người nhận.</summary>
public interface INotificationStore
{
    Task<PagedNotificationsResult> GetPagedAsync(
        Guid recipientUserId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<int> GetUnreadCountAsync(Guid recipientUserId, CancellationToken cancellationToken = default);

    /// <summary>Đánh dấu đã đọc (idempotent). Trả <c>false</c> khi không tồn tại hoặc không thuộc người dùng.</summary>
    Task<bool> MarkReadAsync(Guid recipientUserId, Guid notificationId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Đánh dấu đã đọc toàn bộ thông báo chưa đọc của người dùng; trả số dòng được cập nhật.</summary>
    Task<int> MarkAllReadAsync(Guid recipientUserId, DateTime now, CancellationToken cancellationToken = default);
}
