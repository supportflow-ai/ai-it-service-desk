using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Infrastructure.Notifications;

/// <summary>
/// Khi chưa cấu hình SMTP, giữ nguyên lỗi an toàn cho OTP đặt lại mật khẩu và dùng fallback không gửi cho xác thực email.
/// Không ghi mã hoặc địa chỉ nhận vào log.
/// </summary>
internal sealed class NoOpOtpSender(ILogger<NoOpOtpSender> logger) : IOtpSender
{
    public Task SendPasswordResetCodeAsync(string email, string code, DateTime expiresAt, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogWarning("Chưa cấu hình kênh gửi OTP; mã đặt lại mật khẩu không được gửi.");
        throw new InvalidOperationException("Chưa cấu hình kênh gửi OTP.");
    }

    public Task SendEmailVerificationCodeAsync(string email, string code, DateTime expiresAt, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogWarning("Chưa cấu hình kênh gửi OTP; mã xác thực email không được gửi.");
        return Task.CompletedTask;
    }
}
