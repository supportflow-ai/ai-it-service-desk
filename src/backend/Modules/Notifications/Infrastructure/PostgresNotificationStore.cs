using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Notifications.Application.Contracts;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Domain;

namespace ServiceDesk.Modules.Notifications.Infrastructure;

internal sealed class PostgresNotificationStore(DbContext context) : INotificationStore
{
    public async Task<PagedNotificationsResult> GetPagedAsync(
        Guid recipientUserId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var baseQuery = context.Set<Notification>().AsNoTracking()
            .Where(n => n.RecipientUserId == recipientUserId);

        var unreadCount = await baseQuery.CountAsync(n => !n.IsRead, cancellationToken);
        var filtered = unreadOnly ? baseQuery.Where(n => !n.IsRead) : baseQuery;
        var totalCount = unreadOnly ? unreadCount : await filtered.CountAsync(cancellationToken);

        var items = await filtered
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(n => new NotificationDto(
                n.Id,
                n.EventType,
                n.Title,
                n.Body,
                n.EntityType,
                n.EntityId,
                n.IsRead,
                n.ReadAt,
                n.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedNotificationsResult(items, page, pageSize, totalCount, unreadCount);
    }

    public Task<int> GetUnreadCountAsync(Guid recipientUserId, CancellationToken cancellationToken = default) =>
        context.Set<Notification>().AsNoTracking()
            .CountAsync(n => n.RecipientUserId == recipientUserId && !n.IsRead, cancellationToken);

    public async Task<bool> MarkReadAsync(
        Guid recipientUserId,
        Guid notificationId,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        var updated = await context.Set<Notification>()
            .Where(n => n.Id == notificationId && n.RecipientUserId == recipientUserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, now), cancellationToken);
        if (updated > 0) return true;

        return await context.Set<Notification>().AsNoTracking()
            .AnyAsync(n => n.Id == notificationId && n.RecipientUserId == recipientUserId, cancellationToken);
    }

    public Task<int> MarkAllReadAsync(Guid recipientUserId, DateTime now, CancellationToken cancellationToken = default) =>
        context.Set<Notification>()
            .Where(n => n.RecipientUserId == recipientUserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, now), cancellationToken);
}
