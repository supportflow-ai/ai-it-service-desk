using ServiceDesk.Modules.Notifications.Domain;

namespace ServiceDesk.Modules.Notifications.Application.Ports;

/// <summary>Cổng lưu trữ hàng đợi email outbox phục vụ <c>NotificationEmailWorker</c>.</summary>
public interface INotificationEmailOutboxStore
{
    Task<IReadOnlyList<NotificationEmailOutbox>> ClaimBatchAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default);

    Task MarkSentAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken = default);

    Task MarkFailedAsync(Guid id, Guid leaseId, DateTime now, bool permanent, string failureCode, CancellationToken cancellationToken = default);

    Task<int> PurgeOldAsync(DateTime cutoff, int batchSize, CancellationToken cancellationToken = default);
}
