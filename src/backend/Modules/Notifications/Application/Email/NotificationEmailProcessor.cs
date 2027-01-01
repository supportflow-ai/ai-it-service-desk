using System.Net.Mail;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Notifications.Application.Email;

/// <summary>
/// Xử lý từng dòng outbox email đã được claim: tra email qua <see cref="IUserDirectory"/>,
/// gửi qua <see cref="INotificationEmailSender"/>, phân loại lỗi tạm thời/vĩnh viễn và không bao giờ log email PII.
/// </summary>
internal sealed class NotificationEmailProcessor(
    INotificationEmailOutboxStore outboxStore,
    IUserDirectory userDirectory,
    INotificationEmailSender emailSender,
    IClock clock,
    ILogger<NotificationEmailProcessor> logger)
{
    internal const int SendTimeoutSeconds = 20;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(SendTimeoutSeconds);

    public async Task ProcessItemAsync(NotificationEmailOutbox item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.LeaseId is not { } leaseId)
            throw new InvalidOperationException("Dòng outbox email phải có LeaseId khi xử lý.");

        string? recipientEmail;
        try
        {
            recipientEmail = await userDirectory.FindEmailAsync(item.RecipientUserId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Tra cứu email người nhận thất bại ({ErrorType}, {OutboxId}).",
                ex.GetType().Name, item.Id);
            await outboxStore.MarkFailedAsync(item.Id, leaseId, clock.UtcNow.UtcDateTime,
                permanent: false, "RecipientLookupFailed", cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(recipientEmail))
        {
            await outboxStore.MarkFailedAsync(item.Id, leaseId, clock.UtcNow.UtcDateTime,
                permanent: true, "RecipientEmailMissing", cancellationToken);
            return;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(SendTimeout);
            await emailSender.SendAsync(recipientEmail, item.Subject, item.Body, timeoutCts.Token);
            await outboxStore.MarkSentAsync(item.Id, leaseId, clock.UtcNow.UtcDateTime, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var smtpStatus = (ex as SmtpException)?.StatusCode;
            var permanent = ex is ArgumentException or FormatException or InvalidOperationException ||
                            (smtpStatus is { } status && (int)status >= 500);
            var failureCode = permanent ? "PermanentDeliveryFailure" : "TransientDeliveryFailure";
            await outboxStore.MarkFailedAsync(item.Id, leaseId, clock.UtcNow.UtcDateTime,
                permanent, failureCode, cancellationToken);
            logger.LogWarning("Gửi email thông báo thất bại ({ErrorType}, {SmtpStatus}, {OutboxId}, {Attempt}, {Permanent}).",
                ex.GetType().Name, smtpStatus, item.Id, item.Attempts, permanent);
        }
    }
}
