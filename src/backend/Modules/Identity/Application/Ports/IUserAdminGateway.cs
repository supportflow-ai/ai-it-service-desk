using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Users;

namespace ServiceDesk.Modules.Identity.Application.Ports;

/// <summary>
/// Cổng quản trị người dùng dành cho Admin/Agent (tra cứu theo vai trò, phân quyền, đổi trạng thái, mở khóa).
/// </summary>
public interface IUserAdminGateway
{
    Task<AdminUserPage> ListAdminUsersAsync(int page, int pageSize, string? role, CancellationToken ct, string? query = null, Guid? departmentId = null);

    Task<AccountCreation> CreateAdminUserAsync(
        string email, string password, string? fullName, string? phoneNumber, IReadOnlyList<string> roles,
        Guid? departmentId, bool emailConfirmed, bool mustChangePassword, string? actorUserId, DateTime now, CancellationToken cancellationToken);

    Task<AccountCreation> CreateAdminUserAsync(
        string email, string password, string? fullName, string? phoneNumber, IReadOnlyList<string> roles,
        Guid? departmentId, bool emailConfirmed, DateTime now, CancellationToken cancellationToken) =>
        CreateAdminUserAsync(email, password, fullName, phoneNumber, roles, departmentId, emailConfirmed, false, null, now, cancellationToken);

    /// <summary>Lấy danh sách người dùng theo vai trò cụ thể.</summary>
    Task<IReadOnlyList<UserDirectoryEntry>> GetUsersInRoleAsync(string roleName, CancellationToken cancellationToken);

    /// <summary>
    /// Thay toàn bộ vai trò và, trong cùng giao dịch, thu hồi mọi refresh token của người dùng tại <paramref name="revokeSessionsAt"/>.
    /// Từ chối khi thao tác gỡ vai trò Admin của quản trị viên cuối cùng; các thao tác đổi Admin chạy tuần tự nên
    /// hai yêu cầu đồng thời không thể cùng gỡ hai Admin cuối.
    /// </summary>
    Task<IdentityOperationResult> AssignRolesAsync(
        string userId,
        IReadOnlyList<string> roles,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken,
        string? expectedVersion = null,
        string? actorUserId = null);

    /// <summary>
    /// Vô hiệu hóa hoặc kích hoạt lại tài khoản. Khi vô hiệu hóa, từ chối nếu là quản trị viên hoạt động cuối cùng,
    /// đồng thời đổi security stamp và thu hồi toàn bộ refresh token trong cùng giao dịch.
    /// </summary>
    Task<IdentityOperationResult> SetUserStatusAsync(
        string userId,
        bool isActive,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken,
        string? actorUserId = null);

    /// <summary>Mở khóa tài khoản đang bị khóa tạm do nhập sai mật khẩu (không tự kích hoạt tài khoản đã bị vô hiệu hóa chủ động).</summary>
    Task<IdentityOperationResult> UnlockUserAsync(string userId, CancellationToken cancellationToken, string? actorUserId = null);
}
