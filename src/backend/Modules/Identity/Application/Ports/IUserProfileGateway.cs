using ServiceDesk.Modules.Identity.Application.Contracts;

namespace ServiceDesk.Modules.Identity.Application.Ports;

/// <summary>
/// Cổng quản lý hồ sơ và mật khẩu của người dùng hiện tại.
/// </summary>
public interface IUserProfileGateway
{
    Task<bool> MustChangePasswordAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Tìm kiếm thông tin người dùng theo Id.</summary>
    Task<UserInfo?> FindByIdAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// Đổi mật khẩu và, trong cùng giao dịch, thu hồi mọi refresh token của người dùng tại <paramref name="revokeSessionsAt"/>.
    /// Lỗi ở bước nào thì không bước nào được ghi.
    /// </summary>
    Task<IdentityOperationResult> ChangePasswordAsync(
        string userId,
        string currentPassword,
        string newPassword,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken);

    /// <summary>Cập nhật thông tin hồ sơ của người dùng (họ tên hiển thị, số điện thoại).</summary>
    Task<UserInfo?> UpdateProfileAsync(string userId, string? fullName, string? phoneNumber, string? avatarUrl, bool clearAvatar, CancellationToken cancellationToken);

    Task<UserInfo?> SetAvatarAsync(string userId, string? avatarUrl, string? storageKey, CancellationToken cancellationToken);

    Task<bool> UpdateDepartmentAsync(string userId, Guid? departmentId, DateTime updatedAt, CancellationToken cancellationToken);
}
