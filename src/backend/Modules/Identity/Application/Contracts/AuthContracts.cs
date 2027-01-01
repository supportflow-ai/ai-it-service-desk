namespace ServiceDesk.Modules.Identity.Application.Contracts;

/// <summary>
/// Dữ liệu đầu vào yêu cầu đăng ký tài khoản người dùng mới.
/// </summary>
public sealed record RegisterRequest
{
    /// <summary>Địa chỉ email đăng ký (sử dụng làm tài khoản đăng nhập).</summary>
    public required string Email { get; init; }

    /// <summary>Mật khẩu đăng ký.</summary>
    public required string Password { get; init; }

    /// <summary>Họ và tên đầy đủ của người dùng.</summary>
    public string? FullName { get; init; }

    /// <summary>Vai trò (hệ thống tự động gán Requester, không cho phép client tự chọn).</summary>
    public string? Role { get; init; }
}

/// <summary>
/// Dữ liệu đầu vào yêu cầu đăng nhập hệ thống.
/// </summary>
public sealed record LoginRequest
{
    /// <summary>Địa chỉ email đã đăng ký.</summary>
    public required string Email { get; init; }

    /// <summary>Mật khẩu đăng nhập.</summary>
    public required string Password { get; init; }
}

public sealed record RefreshAuthRequest(string RefreshToken, string? IpAddress = null, string? DeviceInfo = null);

public sealed record RevokeTokenRequest(string RefreshToken);

/// <summary>
/// Kết quả trả về của các thao tác xác thực (đăng ký / đăng nhập).
/// </summary>
public sealed record AuthResult
{
    /// <summary>Cho biết thao tác xác thực thành công hay thất bại.</summary>
    public bool Succeeded { get; init; }

    /// <summary>Mã truy cập JWT Bearer Token khi thành công.</summary>
    public string? Token { get; init; }

    /// <summary>Mã làm mới Refresh Token khi thành công.</summary>
    public string? RefreshToken { get; init; }

    /// <summary>Danh sách lỗi mô tả nếu thao tác thất bại.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Thông tin người dùng sau khi xác thực thành công.</summary>
    public UserInfo? User { get; init; }
    public bool RequiresEmailVerification { get; init; }
    public bool RequiresMfa { get; init; }
    public string? MfaChallengeToken { get; init; }
    public int? MfaChallengeExpiresInSeconds { get; init; }
    public bool IsBrowserSession { get; init; }

    public static AuthResult Success(string token, UserInfo user, string? refreshToken = null) => new()
    {
        Succeeded = true,
        Token = token,
        RefreshToken = refreshToken,
        User = user
    };

    public static AuthResult MfaChallenge(string challengeToken) => new()
    {
        Succeeded = true,
        RequiresMfa = true,
        MfaChallengeToken = challengeToken,
        MfaChallengeExpiresInSeconds = 300
    };

    public static AuthResult Failed(params string[] errors) => new()
    {
        Succeeded = false,
        Errors = errors
    };

    public static AuthResult Failed(IEnumerable<string> errors) => new()
    {
        Succeeded = false,
        Errors = errors.ToList()
    };
}

/// <summary>Kết quả đăng nhập bằng mật khẩu: người dùng và refresh token gốc (chỉ trả cho client một lần).</summary>
public sealed record PasswordSignIn(UserInfo User, string? RawRefreshToken, string? MfaChallengeToken = null, bool RequiresEmailVerification = false,
    Guid? SessionFamilyId = null);
