using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Notifications.Infrastructure;

/// <summary>
/// Cài đặt PostgreSQL của <see cref="INotificationPublisher"/>:
/// - Chống trùng theo <c>deduplication_key</c> (kiểm trước + unique partial index <c>ux_notifications_dedup</c>).
/// - Tạo dòng <see cref="NotificationEmailOutbox"/> (chỉ lưu <c>recipient_user_id</c>, không gửi SMTP trong HTTP request).
/// - Bảo vệ để lỗi thông báo không làm hỏng hoặc làm bẩn <see cref="DbContext"/> của nghiệp vụ chính.
/// </summary>
internal sealed class PostgresNotificationPublisher(
    DbContext context,
    IClock clock,
    ILogger<PostgresNotificationPublisher> logger) : INotificationPublisher
{
    public async Task EnqueueAsync(IReadOnlyCollection<NotificationDispatch> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return;

        var now = clock.UtcNow.UtcDateTime;
        var validItems = DeduplicateInMemory(items);
        if (validItems.Count == 0) return;

        try
        {
            var dedupKeys = validItems
                .Select(i => NormalizeOptional(i.DeduplicationKey, Notification.MaxDeduplicationKeyLength))
                .Where(k => k is not null)
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var existingKeys = dedupKeys.Length == 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : (await context.Set<Notification>().AsNoTracking()
                    .Where(n => n.DeduplicationKey != null && dedupKeys.Contains(n.DeduplicationKey))
                    .Select(n => n.DeduplicationKey!)
                    .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var item in validItems)
            {
                var dedupKey = NormalizeOptional(item.DeduplicationKey, Notification.MaxDeduplicationKeyLength);
                if (dedupKey is not null && existingKeys.Contains(dedupKey))
                    continue;

                var notification = Notification.Create(
                    item.RecipientUserId,
                    Truncate(item.EventType, Notification.MaxEventTypeLength),
                    Truncate(item.Title, Notification.MaxTitleLength),
                    Truncate(item.Body, Notification.MaxBodyLength),
                    now,
                    NormalizeOptional(item.EntityType, Notification.MaxEntityTypeLength),
                    item.EntityId,
                    dedupKey);
                NotificationEmailOutbox? outbox = null;

                if (!string.IsNullOrWhiteSpace(item.EmailSubject))
                {
                    var emailBody = string.IsNullOrWhiteSpace(item.EmailBody) ? item.Body : item.EmailBody;
                    outbox = NotificationEmailOutbox.Create(
                        notification.Id,
                        item.RecipientUserId,
                        Truncate(item.EmailSubject, NotificationEmailOutbox.MaxSubjectLength),
                        Truncate(emailBody, NotificationEmailOutbox.MaxBodyLength),
                        now);
                }

                context.Set<Notification>().Add(notification);
                if (outbox is not null) context.Set<NotificationEmailOutbox>().Add(outbox);
                var transaction = context.Database.CurrentTransaction;
                var savepointName = $"notification_{Guid.NewGuid():N}";
                if (transaction is not null)
                    await transaction.CreateSavepointAsync(savepointName, cancellationToken);
                try
                {
                    await context.SaveChangesAsync(cancellationToken);
                    if (transaction is not null)
                        await transaction.ReleaseSavepointAsync(savepointName, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackToSavepointAsync(savepointName, CancellationToken.None);
                        await transaction.ReleaseSavepointAsync(savepointName, CancellationToken.None);
                    }
                    DetachEntries([notification], outbox is null ? [] : [outbox]);
                    throw;
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackToSavepointAsync(savepointName, CancellationToken.None);
                        await transaction.ReleaseSavepointAsync(savepointName, CancellationToken.None);
                    }
                    DetachEntries([notification], outbox is null ? [] : [outbox]);
                    logger.LogWarning("Bỏ qua thông báo trùng lặp khi ghi đồng thời ({Count} mục).", 1);
                }
                catch (Exception ex)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackToSavepointAsync(savepointName, CancellationToken.None);
                        await transaction.ReleaseSavepointAsync(savepointName, CancellationToken.None);
                    }
                    DetachEntries([notification], outbox is null ? [] : [outbox]);
                    logger.LogWarning("Không thể ghi thông báo ({ErrorType}, {Count} mục).", ex.GetType().Name, 1);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Không thể ghi thông báo ({ErrorType}, {Count} mục).", ex.GetType().Name, validItems.Count);
        }
    }

    private void DetachEntries(IEnumerable<Notification> notifications, IEnumerable<NotificationEmailOutbox> outboxItems)
    {
        foreach (var item in outboxItems)
        {
            var entry = context.Entry(item);
            if (entry.State != EntityState.Detached) entry.State = EntityState.Detached;
        }

        foreach (var item in notifications)
        {
            var entry = context.Entry(item);
            if (entry.State != EntityState.Detached) entry.State = EntityState.Detached;
        }
    }

    private static List<NotificationDispatch> DeduplicateInMemory(IReadOnlyCollection<NotificationDispatch> items)
    {
        var result = new List<NotificationDispatch>(items.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || item.RecipientUserId == Guid.Empty) continue;
            if (string.IsNullOrWhiteSpace(item.EventType) ||
                string.IsNullOrWhiteSpace(item.Title) ||
                string.IsNullOrWhiteSpace(item.Body))
                continue;

            var key = NormalizeOptional(item.DeduplicationKey, Notification.MaxDeduplicationKeyLength);
            if (key is not null && !seenKeys.Add(key))
                continue;

            result.Add(item);
        }
        return result;
    }

    private static string Truncate(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
