using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Domain;

namespace ServiceDesk.Modules.Notifications.Infrastructure;

internal sealed class PostgresNotificationEmailOutboxStore(DbContext context) : INotificationEmailOutboxStore
{
    public async Task<IReadOnlyList<NotificationEmailOutbox>> ClaimBatchAsync(
        DateTime now,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        if (batchSize <= 0) return [];

        await context.Set<NotificationEmailOutbox>()
            .Where(o => o.SentAt == null && o.FailedPermanentlyAt == null &&
                        o.Attempts >= NotificationEmailOutbox.MaxAttempts &&
                        (o.LeaseUntil == null || o.LeaseUntil <= now))
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.FailedPermanentlyAt, now)
                .SetProperty(o => o.FailureCode, "MaxAttemptsExceeded")
                .SetProperty(o => o.LeaseId, (Guid?)null)
                .SetProperty(o => o.LeaseUntil, (DateTime?)null), cancellationToken);

        var lease = Guid.NewGuid();
        var until = now.AddSeconds(NotificationEmailOutbox.LeaseSeconds);

        return await context.Set<NotificationEmailOutbox>().FromSqlInterpolated($"""
            UPDATE public.notification_email_outbox
            SET lease_id = {lease}, lease_until = {until}, attempts = attempts + 1
            WHERE id IN (
                SELECT id FROM public.notification_email_outbox
                WHERE sent_at IS NULL
                  AND failed_permanently_at IS NULL
                  AND next_attempt_at <= {now}
                  AND attempts < {NotificationEmailOutbox.MaxAttempts}
                  AND (lease_until IS NULL OR lease_until <= {now})
                ORDER BY next_attempt_at, created_at, id
                FOR UPDATE SKIP LOCKED
                LIMIT {batchSize}
            )
            RETURNING *
            """).AsNoTracking().ToListAsync(cancellationToken);
    }

    public Task MarkSentAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken = default) =>
        context.Set<NotificationEmailOutbox>()
            .Where(o => o.Id == id && o.LeaseId == leaseId && o.SentAt == null && o.FailedPermanentlyAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.SentAt, now)
                .SetProperty(o => o.LeaseId, (Guid?)null)
                .SetProperty(o => o.LeaseUntil, (DateTime?)null)
                .SetProperty(o => o.FailureCode, (string?)null), cancellationToken);

    public async Task MarkFailedAsync(
        Guid id,
        Guid leaseId,
        DateTime now,
        bool permanent,
        string failureCode,
        CancellationToken cancellationToken = default)
    {
        var current = await context.Set<NotificationEmailOutbox>().AsNoTracking()
            .Where(o => o.Id == id && o.LeaseId == leaseId && o.SentAt == null && o.FailedPermanentlyAt == null)
            .Select(o => new { o.Attempts })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null) return;

        var code = string.IsNullOrWhiteSpace(failureCode)
            ? "UnknownFailure"
            : failureCode.Trim().Length <= NotificationEmailOutbox.MaxFailureCodeLength
                ? failureCode.Trim()
                : failureCode.Trim()[..NotificationEmailOutbox.MaxFailureCodeLength];

        if (NotificationEmailOutbox.ShouldFailPermanently(current.Attempts, permanent))
        {
            await context.Set<NotificationEmailOutbox>()
                .Where(o => o.Id == id && o.LeaseId == leaseId && o.SentAt == null && o.FailedPermanentlyAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.FailedPermanentlyAt, now)
                    .SetProperty(o => o.FailureCode, code)
                    .SetProperty(o => o.LeaseId, (Guid?)null)
                    .SetProperty(o => o.LeaseUntil, (DateTime?)null), cancellationToken);
            return;
        }

        var nextAttemptAt = now.Add(NotificationEmailOutbox.ComputeBackoff(current.Attempts));
        await context.Set<NotificationEmailOutbox>()
            .Where(o => o.Id == id && o.LeaseId == leaseId && o.SentAt == null && o.FailedPermanentlyAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.NextAttemptAt, nextAttemptAt)
                .SetProperty(o => o.FailureCode, code)
                .SetProperty(o => o.LeaseId, (Guid?)null)
                .SetProperty(o => o.LeaseUntil, (DateTime?)null), cancellationToken);
    }

    public Task<int> PurgeOldAsync(DateTime cutoff, int batchSize, CancellationToken cancellationToken = default) =>
        context.Set<NotificationEmailOutbox>()
            .Where(o => (o.SentAt != null && o.SentAt < cutoff) ||
                        (o.FailedPermanentlyAt != null && o.FailedPermanentlyAt < cutoff))
            .OrderBy(o => o.CreatedAt)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
}
