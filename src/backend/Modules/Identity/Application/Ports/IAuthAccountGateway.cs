using ServiceDesk.Modules.Identity.Application.Contracts;

namespace ServiceDesk.Modules.Identity.Application.Ports;

/// <summary>Kết quả tạo tài khoản người dùng.</summary>
public sealed record AccountCreation(UserInfo? User, IReadOnlyList<string> Errors);

/// <summary>
/// Cổng xác thực và đăng ký tài khoản (đăng ký, đăng nhập mật khẩu, kiểm tra email tồn tại).
/// </summary>
public interface IAuthAccountGateway
{
    /// <summary>Tạo tài khoản người dùng mới với vai trò mặc định là Requester.</summary>
    Task<AccountCreation> CreateRequesterAsync(string email, string password, string? fullName, bool emailConfirmed, CancellationToken cancellationToken);
    Task<AccountCreation> CreateRequesterAsync(string email, string password, string? fullName, CancellationToken cancellationToken) =>
        CreateRequesterAsync(email, password, fullName, true, cancellationToken);

    /// <summary>
    /// Kiểm mật khẩu và, khi đúng, lưu refresh token mới trong cùng giao dịch giữ khóa người dùng.
    /// Trả null khi sai thông tin hoặc tài khoản đang bị khóa.
    /// </summary>
    Task<PasswordSignIn?> SignInAsync(string email, string password, DateTime now, bool requireEmailVerification,
        bool isBrowserSession, string? ipAddress, string? userAgent, CancellationToken cancellationToken);
    Task<PasswordSignIn?> SignInAsync(string email, string password, DateTime now, CancellationToken cancellationToken) =>
        SignInAsync(email, password, now, false, false, null, null, cancellationToken);

    /// <summary>Email đã có tài khoản hay chưa.</summary>
    Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken);
}
