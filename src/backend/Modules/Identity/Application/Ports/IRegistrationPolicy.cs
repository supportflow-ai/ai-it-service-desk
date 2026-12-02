namespace ServiceDesk.Modules.Identity.Application.Ports;

/// <summary>Chính sách kiểm soát quyền tự đăng ký tài khoản (bật/tắt và tên miền email hợp lệ).</summary>
public interface IRegistrationPolicy
{
    bool IsAllowed(string email, out string? errorMessage);
}
