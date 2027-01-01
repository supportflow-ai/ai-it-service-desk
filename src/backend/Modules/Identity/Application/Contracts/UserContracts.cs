using System.Text.Json.Serialization;

namespace ServiceDesk.Modules.Identity.Application.Contracts;

/// <summary>
/// Thông tin tài khoản người dùng và danh sách các vai trò (Roles) được cấp quyền.
/// </summary>
public sealed record UserInfo
{
    /// <summary>Mã định danh duy nhất của người dùng.</summary>
    public required string UserId { get; init; }

    /// <summary>Địa chỉ email tài khoản.</summary>
    public required string Email { get; init; }

    /// <summary>Họ và tên người dùng.</summary>
    public string? FullName { get; init; }

    /// <summary>Số điện thoại liên hệ của người dùng.</summary>
    public string? PhoneNumber { get; init; }

    /// <summary>Danh sách các vai trò (Requester, Agent, Admin).</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Dấu bảo mật hiện tại của tài khoản để phát hiện phiên/JWT đã bị thu hồi.</summary>
    [JsonIgnore]
    public string? SecurityStamp { get; init; }

    public Guid? DepartmentId { get; init; }
    public string? DepartmentName { get; init; }
    public string? AvatarUrl { get; init; }
    public bool? EmailConfirmed { get; init; }
    public bool? MfaEnabled { get; init; }
    public bool? MustChangePassword { get; init; }
}

public sealed record AdminCreateUserRequest(
    string Email,
    string? FullName,
    string? PhoneNumber,
    Guid? DepartmentId,
    IReadOnlyList<string> Roles,
    string? InitialPassword = null,
    bool SendInvite = true);

public sealed record AdminCreateUserResponse(
    string UserId,
    string Email,
    string? FullName,
    string[] Roles,
    Guid? DepartmentId,
    bool InviteQueued);

public sealed record UpdateUserDepartmentRequest(Guid? DepartmentId);

public sealed record AssignRolesRequest(IReadOnlyList<string> Roles, string ExpectedVersion);

public sealed record AdminUserRow(
    string UserId,
    string? FullName,
    string[] Roles,
    string Version,
    string? Email = null,
    bool IsActive = true,
    bool IsLockedOut = false,
    Guid? DepartmentId = null,
    string? DepartmentName = null,
    string? AvatarUrl = null,
    bool? EmailConfirmed = null,
    bool? MfaEnabled = null,
    bool? MustChangePassword = null);
public sealed record AdminUserPage(AdminUserRow[] Items, int Page, int PageSize, int TotalCount);

public sealed record IdentityOperationResult(bool Succeeded, IReadOnlyList<string> Errors)
{
    public static IdentityOperationResult Success() => new(true, []);
    public static IdentityOperationResult Failed(params string[] errors) => new(false, errors);
    public static IdentityOperationResult Failed(IEnumerable<string> errors) => new(false, errors.ToArray());
}
