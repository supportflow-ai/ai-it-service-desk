using System.Globalization;
using System.Net.Mail;
using System.Text;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Notifications;

internal static class EmailVerificationEmail
{
    public const string Subject = "Mã xác thực email SupportFlow";

    public static MailMessage Create(SmtpEmailOptions options, string recipient, string code, DateTime expiresAt)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var expiry = expiresAt.ToUniversalTime().ToString("HH:mm 'UTC' dd/MM/yyyy", CultureInfo.InvariantCulture);
        var body = new StringBuilder()
            .AppendLine("Xin chào,")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"Mã xác thực email SupportFlow của bạn là: {code}")
            .AppendLine(CultureInfo.InvariantCulture, $"Mã hết hạn lúc {expiry} và chỉ dùng được một lần.")
            .AppendLine()
            .AppendLine("Nếu bạn không tạo tài khoản SupportFlow, hãy bỏ qua email này.")
            .ToString();
        var message = new MailMessage
        {
            From = new MailAddress(options.FromAddress, options.FromName, Encoding.UTF8),
            Subject = Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = body,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(recipient));
        return message;
    }
}
