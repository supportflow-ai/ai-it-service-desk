using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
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
}
