using Npgsql;

namespace ServiceDesk.Platform.Options;

/// <summary>
/// Các tùy chọn cấu hình kết nối cơ sở dữ liệu PostgreSQL.
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Chuỗi kết nối tới cơ sở dữ liệu PostgreSQL.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Chỉ kiểm cú pháp và có Host; không kết nối, để database gián đoạn không bị coi là lỗi cấu hình.</summary>
    public bool IsValid()
    {
        try
        {
            var parsed = new NpgsqlConnectionStringBuilder(ConnectionString);
            return !string.IsNullOrWhiteSpace(parsed.Host) && parsed.Port is > 0 and <= 65535;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidCastException or OverflowException)
        {
            // Không truyền tiếp ngoại lệ gốc: thông báo của nó có thể chứa một phần chuỗi kết nối.
            return false;
        }
    }
}
