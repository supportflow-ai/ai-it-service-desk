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

        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        if (OperatingSystem.IsWindows() && fullPath.Length == 2 && fullPath[1] == ':')
        {
            fullPath += Path.DirectorySeparatorChar;
        }

        // Kiểm tra đích và mọi ancestor sau root hệ thống; root được giữ nguyên.
        var root = Path.GetPathRoot(fullPath)!;
        var current = fullPath;
        while (!string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            if (new DirectoryInfo(current).LinkTarget is not null || new FileInfo(current).LinkTarget is not null)
            {
                throw new OptionsValidationException(
                    SectionName,
                    typeof(IdentityDataProtectionOptions),
                    ["DataProtection:KeysPath không được nằm trên symbolic link hoặc là symbolic link."]);
            }
            if (File.Exists(current))
            {
                throw new OptionsValidationException(SectionName, typeof(IdentityDataProtectionOptions),
                    ["DataProtection:KeysPath và các thư mục cha không được là tệp thường."]);
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)) break;
            current = parent;
        }

        return fullPath;
    }
}
