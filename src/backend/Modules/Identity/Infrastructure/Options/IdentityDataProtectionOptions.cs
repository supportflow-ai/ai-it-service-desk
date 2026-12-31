using Microsoft.Extensions.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Options;

/// <summary>
/// Tùy chọn lưu trữ bền vững cho ASP.NET Core Data Protection key ring.
/// Khi để trống <see cref="KeysPath"/>, ứng dụng giữ hành vi mặc định và phát cảnh báo ở môi trường ngoài Development/Testing.
/// </summary>
public sealed class IdentityDataProtectionOptions
{
    public const string SectionName = "DataProtection";

    /// <summary>
    /// Đường dẫn tuyệt đối tới thư mục lưu XML key ring (bind từ <c>DataProtection__KeysPath</c>).
    /// Volume dùng chung phải cho phép ghi bởi non-root UID 1654 (<c>$APP_UID</c>) trên API và Worker.
    /// </summary>
    public string? KeysPath { get; set; }

    /// <summary>
    /// Tên ứng dụng cố định cho Data Protection. Chỉ đặt tường minh khi đã sẵn sàng rollout vì đổi giá trị sẽ làm mất hiệu lực cookie/payload cũ.
    /// </summary>
    public string? ApplicationName { get; set; }

    public static string ValidateAndNormalizeKeysPath(string rawPath)
    {
        var trimmed = rawPath.Trim();
        if (trimmed.Length == 0 || trimmed.Contains('\0', StringComparison.Ordinal))
        {
            throw new OptionsValidationException(
                SectionName,
                typeof(IdentityDataProtectionOptions),
                ["DataProtection:KeysPath không được rỗng hoặc chứa ký tự null."]);
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new OptionsValidationException(
                SectionName,
                typeof(IdentityDataProtectionOptions),
                ["DataProtection:KeysPath phải là đường dẫn tuyệt đối."]);
        }

        if (trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Contains("..", StringComparer.Ordinal))
        {
            throw new OptionsValidationException(
                SectionName,
                typeof(IdentityDataProtectionOptions),
                ["DataProtection:KeysPath không được chứa thành phần duyệt ngược thư mục (..)."]);
        }

        var fullPath = Path.GetFullPath(trimmed);
        // Từ chối khi chính đích KeysPath là symbolic link (tránh ảnh hưởng ancestor symlink hợp lệ như /tmp trên một số hệ điều hành).
        if (new DirectoryInfo(fullPath).LinkTarget is not null || new FileInfo(fullPath).LinkTarget is not null)
        {
            throw new OptionsValidationException(
                SectionName,
                typeof(IdentityDataProtectionOptions),
                ["DataProtection:KeysPath không được là symbolic link."]);
        }

        return fullPath;
    }
}
