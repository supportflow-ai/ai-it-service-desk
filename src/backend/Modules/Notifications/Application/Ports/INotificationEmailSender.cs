namespace ServiceDesk.Modules.Notifications.Application.Ports;

/// <summary>Cổng gửi email thông báo (chỉ gọi từ host nền Worker, không gọi trong HTTP request).</summary>
public interface INotificationEmailSender
{
    Task SendAsync(string recipientEmail, string subject, string body, CancellationToken cancellationToken = default);
}
