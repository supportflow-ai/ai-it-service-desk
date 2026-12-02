namespace ServiceDesk.Modules.Identity.Infrastructure.Options;

public sealed class RegistrationOptions
{
    public const string SectionName = "Auth:Registration";

    /// <summary>Bật/tắt chức năng tự đăng ký công khai. Ở Production khuyến nghị đặt false nếu cấp tài khoản nội bộ.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Danh sách tên miền email được phép tự đăng ký (rỗng = không giới hạn theo tên miền).</summary>
    public string[] AllowedDomains { get; set; } = [];
}
