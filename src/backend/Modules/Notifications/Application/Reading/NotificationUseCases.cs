using ServiceDesk.Modules.Notifications.Application.Contracts;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Notifications.Application.Reading;

public interface IGetNotifications
{
    Task<PagedNotificationsResult> ExecuteAsync(
        bool unreadOnly = false,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);
}

public interface IGetUnreadNotificationCount
{
    Task<UnreadCountResponse> ExecuteAsync(CancellationToken cancellationToken = default);
}

public interface IMarkNotificationRead
{
    Task<MarkNotificationReadResponse> ExecuteAsync(Guid notificationId, CancellationToken cancellationToken = default);
}

public interface IMarkAllNotificationsRead
{
    Task<MarkAllReadResponse> ExecuteAsync(CancellationToken cancellationToken = default);
}

internal sealed class GetNotificationsUseCase(
    INotificationStore store,
    ICurrentUser currentUser) : IGetNotifications
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public Task<PagedNotificationsResult> ExecuteAsync(
        bool unreadOnly = false,
        int page = 1,
        int pageSize = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var userId = AuthenticatedActor.RequireId(currentUser);
        if (page < 1) throw new ArgumentException("Số trang phải lớn hơn hoặc bằng 1.", nameof(page));
        if (pageSize is < 1 or > MaxPageSize)
            throw new ArgumentException($"Kích thước trang phải nằm trong khoảng 1–{MaxPageSize}.", nameof(pageSize));
        if (((long)page - 1) * pageSize > int.MaxValue)
            throw new ArgumentException("Số trang vượt quá giới hạn.", nameof(page));

        return store.GetPagedAsync(userId, unreadOnly, page, pageSize, cancellationToken);
    }
}

internal sealed class GetUnreadNotificationCountUseCase(
    INotificationStore store,
    ICurrentUser currentUser) : IGetUnreadNotificationCount
{
    public async Task<UnreadCountResponse> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var userId = AuthenticatedActor.RequireId(currentUser);
        var count = await store.GetUnreadCountAsync(userId, cancellationToken);
        return new UnreadCountResponse(count);
    }
}

internal sealed class MarkNotificationReadUseCase(
    INotificationStore store,
    ICurrentUser currentUser,
    IClock clock) : IMarkNotificationRead
{
    public async Task<MarkNotificationReadResponse> ExecuteAsync(Guid notificationId, CancellationToken cancellationToken = default)
    {
        var userId = AuthenticatedActor.RequireId(currentUser);
        if (notificationId == Guid.Empty)
            throw new KeyNotFoundException("Không tìm thấy thông báo.");

        var updated = await store.MarkReadAsync(userId, notificationId, clock.UtcNow.UtcDateTime, cancellationToken);
        if (!updated)
            throw new KeyNotFoundException("Không tìm thấy thông báo.");

        return new MarkNotificationReadResponse(notificationId, true);
    }
}

internal sealed class MarkAllNotificationsReadUseCase(
    INotificationStore store,
    ICurrentUser currentUser,
    IClock clock) : IMarkAllNotificationsRead
{
    public async Task<MarkAllReadResponse> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var userId = AuthenticatedActor.RequireId(currentUser);
        var count = await store.MarkAllReadAsync(userId, clock.UtcNow.UtcDateTime, cancellationToken);
        return new MarkAllReadResponse(count);
    }
}
