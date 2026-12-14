using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal sealed class ConfiguredRegistrationPolicy(IOptions<RegistrationOptions> options) : IRegistrationPolicy
{
    public bool IsAllowed(string email, out string? errorMessage)
    {
        var config = options.Value;
        if (!config.Enabled)
        {
            errorMessage = "Chức năng tự đăng ký tài khoản hiện đang tắt.";
            return false;
        }

        if (config.AllowedDomains is { Length: > 0 })
        {
            var normalized = email?.Trim() ?? string.Empty;
            var atIndex = normalized.LastIndexOf('@');
            var domain = atIndex >= 0 && atIndex < normalized.Length - 1
                ? normalized[(atIndex + 1)..]
                : string.Empty;

            if (!config.AllowedDomains.Any(allowed =>
                    !string.IsNullOrWhiteSpace(allowed) &&
                    string.Equals(domain, allowed.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                errorMessage = "Tên miền email không thuộc danh sách được phép đăng ký.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }
}
