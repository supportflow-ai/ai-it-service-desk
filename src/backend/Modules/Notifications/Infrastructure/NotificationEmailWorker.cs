using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Notifications.Application.Email;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Notifications.Infrastructure;

/// <summary>
/// Worker nền xử lý <c>notification_email_outbox</c> (chỉ chạy trong <c>Hosts/Worker</c>):
/// claim theo batch bằng <c>FOR UPDATE SKIP LOCKED</c>, lease 60s, retry tối đa 5 lần và dọn dòng cũ hơn 30 ngày.
/// Chỉ claim một email mỗi lượt để lookup, cập nhật DB và SMTP nằm trong một lease.
/// </summary>
internal sealed class NotificationEmailWorker(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<NotificationEmailWorker> logger) : BackgroundService
{
    internal const int BatchSize = 1;
    private const int PurgeBatchSize = 200;
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);
    private DateTime _nextPurgeAt = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delaySeconds = 2;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var outboxStore = scope.ServiceProvider.GetRequiredService<INotificationEmailOutboxStore>();
                var processor = scope.ServiceProvider.GetRequiredService<NotificationEmailProcessor>();
                var now = clock.UtcNow.UtcDateTime;

                if (now >= _nextPurgeAt)
                {
                    var purged = await outboxStore.PurgeOldAsync(
                        now.AddDays(-NotificationEmailOutbox.RetentionDays), PurgeBatchSize, stoppingToken);
                    _nextPurgeAt = now.Add(PurgeInterval);
                    if (purged > 0)
                        logger.LogInformation("Đã dọn {PurgedCount} dòng email outbox cũ hơn {Days} ngày.", purged, NotificationEmailOutbox.RetentionDays);
                }

                var batch = await outboxStore.ClaimBatchAsync(now, BatchSize, stoppingToken);
                if (batch.Count > 0)
                {
                    delaySeconds = 2;
                    foreach (var item in batch)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        await processor.ProcessItemAsync(item, stoppingToken);
                    }
                    if (batch.Count == BatchSize)
                        continue;
                }
                else
                {
                    delaySeconds = Math.Min(15, delaySeconds * 2);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError("NotificationEmailWorker gặp lỗi ({ErrorType}).", ex.GetType().Name);
                delaySeconds = Math.Min(15, delaySeconds * 2);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
