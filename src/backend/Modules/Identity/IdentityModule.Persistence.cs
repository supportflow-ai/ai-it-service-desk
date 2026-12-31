using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity;

public static partial class IdentityModule
{
    /// <summary>
    /// Đăng ký danh bạ người dùng (<see cref="IUserDirectory"/>) mà module khác dùng để tra vai trò và tên hiển thị.
    /// Chỉ cần bí danh <see cref="DbContext"/>, không cần UserManager, nên host nền cũng gọi được.
    /// </summary>
    public static IServiceCollection AddIdentityUserDirectory(this IServiceCollection services)
    {
        services.TryAddScoped<IUserDirectory, IdentityUserDirectory>();
        return services;
    }

    /// <summary>
    /// Đăng ký kho người dùng/vai trò ASP.NET Core Identity trên <typeparamref name="TContext"/>,
    /// bí danh <see cref="DbContext"/> cho adapter của module, các gateway tài khoản và kho token/OTP/phòng ban.
    /// </summary>
    public static IServiceCollection AddIdentityPersistence<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.AddIdentityCoreStores<TContext>();
        services.AddIdentityUserDirectory();
        services.AddScoped<IAuthAccountGateway, AuthAccountGateway>();
        services.AddScoped<IEmailVerificationGateway, PostgresEmailVerificationGateway>();
        services.AddScoped<IIdentitySecurityGateway, PostgresIdentitySecurityGateway>();
        services.AddScoped<ISecurityAuditLogStore, PostgresSecurityAuditLogStore>();
        services.AddScoped<IIdentityMaintenance, PostgresIdentityMaintenance>();
        services.AddSingleton<MfaSecretProtector>();
        services.AddScoped<IUserProfileGateway, UserProfileGateway>();
        services.AddScoped<IUserAdminGateway, UserAdminGateway>();
        services.AddScoped<IPasswordResetGateway, PasswordResetGateway>();
        services.AddScoped<IRefreshTokenStore, PostgresRefreshTokenStore>();
        services.AddScoped<PostgresOtpCodeStore>();
        services.AddScoped<IOtpCodeStore>(sp => sp.GetRequiredService<PostgresOtpCodeStore>());
        services.AddScoped<IDepartmentQueries, PostgresDepartmentQueries>();
        services.AddScoped<IDepartmentStore, PostgresDepartmentStore>();
        return services;
    }

    public static IServiceCollection AddIdentityCoreStores<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.AddDataProtection();
        services.AddIdentityCore<IdentityUser>(options =>
        {
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredLength = 8;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddRoles<IdentityRole>().AddEntityFrameworkStores<TContext>().AddDefaultTokenProviders();
        services.TryAddScoped<DbContext>(sp => sp.GetRequiredService<TContext>());
        return services;
    }

    /// <summary>
    /// Cấu hình lưu trữ bền vững cho Data Protection key ring khi <c>DataProtection:KeysPath</c> được đặt.
    /// Chỉ gọi <c>SetApplicationName</c> khi <c>DataProtection:ApplicationName</c> được cấu hình tường minh để tránh vô hiệu hóa cookie/payload cũ khi rollout.
    /// </summary>
    public static IServiceCollection ConfigureIdentityDataProtection(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(IdentityDataProtectionOptions.SectionName);
        services.AddOptions<IdentityDataProtectionOptions>().Bind(section);

        var dataProtection = services.AddDataProtection();
        var applicationName = section[nameof(IdentityDataProtectionOptions.ApplicationName)];
        if (!string.IsNullOrWhiteSpace(applicationName))
        {
            dataProtection.SetApplicationName(applicationName.Trim());
        }

        var keysPath = section[nameof(IdentityDataProtectionOptions.KeysPath)];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            var normalizedPath = IdentityDataProtectionOptions.ValidateAndNormalizeKeysPath(keysPath);
            Directory.CreateDirectory(normalizedPath);
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(normalizedPath));
        }

        return services;
    }

    /// <summary>
    /// Ghi cảnh báo lúc khởi động host nếu chạy ngoài Development/Testing mà chưa cấu hình <c>DataProtection:KeysPath</c>.
    /// Không chặn khởi động để tránh phá deploy/rollback hiện hành khi hạ tầng chưa gắn volume.
    /// </summary>
    public static void LogDataProtectionWarningIfUnconfigured(this IServiceProvider services)
    {
        var environment = services.GetService<IHostEnvironment>();
        if (environment is null || environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        var options = services.GetService<IOptions<IdentityDataProtectionOptions>>()?.Value;
        if (string.IsNullOrWhiteSpace(options?.KeysPath))
        {
            var logger = services.GetService<ILoggerFactory>()?.CreateLogger(typeof(IdentityModule).FullName!);
            logger?.LogWarning(
                "DataProtection:KeysPath chưa được cấu hình ở môi trường {EnvironmentName}; khóa Data Protection không được lưu bền qua lần khởi động lại hoặc chia sẻ giữa các replica.",
                environment.EnvironmentName);
        }
    }
}
