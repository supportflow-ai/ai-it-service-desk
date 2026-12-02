using ServiceDesk.Modules.Identity.Application.Contracts;

namespace ServiceDesk.Modules.Identity.Application.Ports;

/// <summary>Kết quả tạo tài khoản người dùng.</summary>
public sealed record AccountCreation(UserInfo? User, IReadOnlyList<string> Errors);

/// <summary>
/// Cổng giao tiếp với tầng hạ tầng quản lý tài khoản người dùng (ASP.NET Core Identity).
/// </summary>
public interface IUserAccountGateway
{
    /// <summary>Tạo tài khoản người dùng mới với vai trò mặc định là Requester.</summary>
    Task<AccountCreation> CreateRequesterAsync(string email, string password, string? fullName, CancellationToken cancellationToken);

    /// <summary>
    /// Kiểm mật khẩu và, khi đúng, lưu refresh token mới trong cùng giao dịch giữ khóa người dùng.
    /// Trả null khi sai thông tin hoặc tài khoản đang bị khóa.
    /// </summary>
    Task<PasswordSignIn?> SignInAsync(string email, string password, DateTime now, CancellationToken cancellationToken);

    /// <summary>Tìm kiếm thông tin người dùng theo Id.</summary>
    Task<UserInfo?> FindByIdAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Lấy danh sách người dùng theo vai trò cụ thể.</summary>
    Task<IReadOnlyList<UserInfo>> GetUsersInRoleAsync(string roleName, CancellationToken cancellationToken);

    /// <summary>
    /// Đổi mật khẩu và, trong cùng giao dịch, thu hồi mọi refresh token của người dùng tại <paramref name="revokeSessionsAt"/>.
    /// Lỗi ở bước nào thì không bước nào được ghi.
    /// </summary>
    Task<IdentityOperationResult> ChangePasswordAsync(string userId, string currentPassword, string newPassword, DateTime revokeSessionsAt,
        CancellationToken cancellationToken);

    /// <summary>Email đã có tài khoản hay chưa.</summary>
    Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Thay toàn bộ vai trò và, trong cùng giao dịch, thu hồi mọi refresh token của người dùng tại <paramref name="revokeSessionsAt"/>.
    /// Từ chối khi thao tác gỡ vai trò Admin của quản trị viên cuối cùng; các thao tác đổi Admin chạy tuần tự nên
    /// hai yêu cầu đồng thời không thể cùng gỡ hai Admin cuối.
    /// </summary>
    Task<IdentityOperationResult> AssignRolesAsync(string userId, IReadOnlyList<string> roles, DateTime revokeSessionsAt,
        CancellationToken cancellationToken);

    /// <summary>Cập nhật thông tin hồ sơ của người dùng (họ tên hiển thị, số điện thoại).</summary>
    Task<UserInfo?> UpdateProfileAsync(string userId, string? fullName, string? phoneNumber, CancellationToken cancellationToken);

    /// <summary>
    /// Vô hiệu hóa hoặc kích hoạt lại tài khoản. Khi vô hiệu hóa, từ chối nếu là quản trị viên hoạt động cuối cùng,
    /// đồng thời đổi security stamp và thu hồi toàn bộ refresh token trong cùng giao dịch.
    /// </summary>
    Task<IdentityOperationResult> SetUserStatusAsync(string userId, bool isActive, DateTime revokeSessionsAt, CancellationToken cancellationToken);

    /// <summary>Mở khóa tài khoản đang bị khóa tạm do nhập sai mật khẩu (không tự kích hoạt tài khoản đã bị vô hiệu hóa chủ động).</summary>
    Task<IdentityOperationResult> UnlockUserAsync(string userId, CancellationToken cancellationToken);
}
