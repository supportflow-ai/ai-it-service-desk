using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Infrastructure.Options;

namespace ServiceDesk.Modules.Notifications.Infrastructure;

/// <summary>Kênh gửi rỗng khi chưa cấu hình <c>Email:Smtp:Host</c> (dev/test).</summary>
internal sealed class NoOpNotificationEmailSender : INotificationEmailSender
{
    public Task SendAsync(string recipientEmail, string subject, string body, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>
/// Gửi email thông báo qua SMTP (chỉ chạy trong Worker).
/// Không ghi raw exception hay địa chỉ người nhận vào log để tránh rò rỉ PII.
/// </summary>
internal sealed class SmtpNotificationEmailSender(
    IOptions<NotificationSmtpOptions> options,
    ILogger<SmtpNotificationEmailSender> logger) : INotificationEmailSender
{
    public async Task SendAsync(string recipientEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        using var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress, settings.FromName),
            Subject = subject,
            Body = body,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(recipientEmail));

        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = settings.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        if (!string.IsNullOrEmpty(settings.UserName))
        {
            client.Credentials = new NetworkCredential(settings.UserName, settings.Password);
        }

        try
        {
            await client.SendMailAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException or FormatException)
        {
            logger.LogError("Gửi email thông báo qua SMTP thất bại ({ErrorType}, {SmtpStatus}).",
                ex.GetType().Name, (ex as SmtpException)?.StatusCode);
            throw;
        }
    }
}
