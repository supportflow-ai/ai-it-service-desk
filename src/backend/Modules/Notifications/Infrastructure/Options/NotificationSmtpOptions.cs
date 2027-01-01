namespace ServiceDesk.Modules.Notifications.Infrastructure.Options;

/// <summary>
/// Tùy chọn SMTP dùng chung section <c>Email:Smtp</c> với module Identity.
/// Để trống <see cref="Host"/> thì dùng <c>NoOpNotificationEmailSender</c>.
/// </summary>
public sealed class NotificationSmtpOptions
{
    public const string SectionName = "Email:Smtp";

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "SupportFlow";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);
}
