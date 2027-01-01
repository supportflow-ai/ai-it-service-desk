using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Application.Passwords;
using ServiceDesk.Modules.Identity.Application.Departments;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity;

/// <summary>
/// Điểm vào duy nhất của module Identity cho composition root.
/// <list type="bullet">
/// <item><see cref="AddIdentityModule"/>: use case và cấp phát JWT.</item>
/// <item><see cref="AddIdentityPersistence{TContext}"/>: kho ASP.NET Core Identity trên DbContext dùng chung
/// và các gateway tài khoản. Tách riêng vì module không biết kiểu DbContext cụ thể; host truyền vào.</item>
/// </list>
/// </summary>
public static partial class IdentityModule
{
    /// <summary>Đăng ký use case và hạ tầng cấp token của Identity.</summary>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddIdentityApplication().AddIdentityInfrastructure(configuration);

    /// <summary>Đăng ký use case của Identity.</summary>
    public static IServiceCollection AddIdentityApplication(this IServiceCollection services)
    {
        services.AddScoped<IRegisterUser, RegisterUserUseCase>();
        services.AddScoped<ILoginUser, LoginUserUseCase>();
        services.AddScoped<MfaUseCases>();
        services.AddScoped<ISetupMfa>(sp => sp.GetRequiredService<MfaUseCases>());
        services.AddScoped<IEnableMfa>(sp => sp.GetRequiredService<MfaUseCases>());
        services.AddScoped<IDisableMfa>(sp => sp.GetRequiredService<MfaUseCases>());
        services.AddScoped<IRegenerateMfaRecoveryCodes>(sp => sp.GetRequiredService<MfaUseCases>());
        services.AddScoped<ILoginWithMfa>(sp => sp.GetRequiredService<MfaUseCases>());
        services.AddSingleton<IAuthPolicy, ConfiguredAuthPolicy>();
        services.AddScoped<IssueEmailVerificationUseCase>();
        services.AddScoped<IIssueEmailVerification>(sp => sp.GetRequiredService<IssueEmailVerificationUseCase>());
        services.AddScoped<IResendEmailVerification>(sp => sp.GetRequiredService<IssueEmailVerificationUseCase>());
        services.AddScoped<IVerifyEmail, VerifyEmailUseCase>();
        services.AddScoped<IGetCurrentUser, GetCurrentUserUseCase>();
        services.AddScoped<IGetUsersByRole, GetUsersByRoleUseCase>();
        services.AddScoped<IManageSessions, SessionManagementUseCase>();
        services.AddScoped<SecurityAuditQueryUseCases>();
        services.AddScoped<IGetSecurityAuditLogs>(sp => sp.GetRequiredService<SecurityAuditQueryUseCases>());
        services.AddScoped<IGetOwnSecurityEvents>(sp => sp.GetRequiredService<SecurityAuditQueryUseCases>());
        services.AddScoped<IRefreshAuth, RefreshAuthUseCase>();
        services.AddScoped<IRevokeToken, RevokeTokenUseCase>();
        services.AddScoped<IGetDepartments, GetDepartmentsUseCase>();
        services.AddScoped<IChangePassword, ChangePasswordUseCase>();
        services.AddScoped<IForgotPassword, ForgotPasswordUseCase>();
        services.AddScoped<PasswordResetCodeIssuer>();
        services.AddScoped<IResetPassword, ResetPasswordUseCase>();
        services.AddScoped<IListAdminUsers, ListAdminUsersUseCase>();
        services.AddScoped<ICreateAdminUser, CreateAdminUserUseCase>();
        services.AddScoped<IUpdateUserDepartment, UpdateUserDepartmentUseCase>();
        services.AddScoped<IAssignUserRoles, AssignUserRolesUseCase>();
        services.AddScoped<IUpdateUserStatus, UpdateUserStatusUseCase>();
        services.AddScoped<IUnlockUser, UnlockUserUseCase>();
        services.AddScoped<IUpdateCurrentUserProfile, UpdateCurrentUserProfileUseCase>();
        services.AddScoped<IManageCurrentUserAvatar, ManageCurrentUserAvatarUseCase>();
        services.AddScoped<ICreateDepartment, CreateDepartmentUseCase>();
        services.AddScoped<IUpdateDepartment, UpdateDepartmentUseCase>();
        return services;
    }

    /// <summary>
    /// Đăng ký trình cấp JWT, cổng gửi OTP và kiểm tra cấu hình <see cref="JwtOptions"/>, <see cref="SmtpEmailOptions"/> lúc khởi động.
    /// Ngoài Development/Testing, thiếu <c>Email:Smtp:Host</c> sẽ chặn khởi động; hai môi trường này có thể dùng <see cref="NoOpOtpSender"/>.
    /// </summary>
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.ConfigureIdentityDataProtection(configuration);
        services.TryAddScoped<IAccessTokenRevocationStore, PostgresAccessTokenRevocationStore>();
        services.AddSingleton<IAccessTokenIssuer, JwtTokenGenerator>();
        AddPasswordResetServices(services, configuration);
        services.AddSingleton(provider => new Presentation.BrowserAccessLifetime(
            TimeSpan.FromMinutes(provider.GetRequiredService<IOptions<JwtOptions>>().Value.ExpiryMinutes)));
        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.SectionName)).ValidateOnStart();
        services.AddOptions<AuthOptions>().Bind(configuration.GetSection(AuthOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddOptions<RegistrationOptions>().Bind(configuration.GetSection(RegistrationOptions.SectionName));
        services.AddSingleton<IRegistrationPolicy, ConfiguredRegistrationPolicy>();
        return services;
    }

    /// <summary>
    /// Đăng ký tác vụ nền xử lý hàng đợi mã OTP cho host Worker.
    /// Không gọi từ <c>Hosts/Api</c> để tránh nhiều replica HTTP cùng poll PostgreSQL.
    /// </summary>
    public static IServiceCollection AddIdentityWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.ConfigureIdentityDataProtection(configuration);
        AddPasswordResetServices(services, configuration);
        services.TryAddScoped<IAccessTokenRevocationStore, PostgresAccessTokenRevocationStore>();
        services.TryAddScoped<PasswordResetCodeIssuer>();
        services.AddHostedService<PasswordResetQueueProcessor>();
        services.AddHostedService<EmailVerificationQueueProcessor>();
        services.AddHostedService<AccessTokenRevocationPurgeWorker>();
        services.AddHostedService<MfaLoginChallengeCleanupWorker>();
        return services;
    }

    private static void AddPasswordResetServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OtpProtectionOptions>().Bind(configuration.GetSection(OtpProtectionOptions.SectionName))
            .Validate(o => o.HasValidKey(), "Otp:Key cần khóa riêng 32 byte được mã hóa Base64.").ValidateOnStart();
        services.TryAddSingleton<IOtpCodeProtector, OtpCodeProtector>();
        // Quên mật khẩu: endpoint chỉ xếp hàng, phát và gửi mã chạy nền để phản hồi không lộ email nào tồn tại.
        services.TryAddSingleton<PasswordResetWakeup>();
        services.TryAddSingleton<EmailVerificationWakeup>();
        services.TryAddScoped<PostgresPasswordResetJobStore>();
        services.TryAddScoped<IPasswordResetQueue>(sp => sp.GetRequiredService<PostgresPasswordResetJobStore>());
        services.TryAddScoped<IPasswordResetJobStore>(sp => sp.GetRequiredService<PostgresPasswordResetJobStore>());
        var smtpSection = configuration.GetSection(SmtpEmailOptions.SectionName);
        services.AddOptions<SmtpEmailOptions>().Bind(smtpSection)
            .Validate<IHostEnvironment>((options, environment) =>
                    environment.IsDevelopment() || environment.IsEnvironment("Testing") || options.IsConfigured,
                "Email:Smtp:Host là bắt buộc ngoài Development và Testing; thiếu thì mã đặt lại mật khẩu và xác thực email không được gửi.")
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SmtpEmailOptions>, SmtpEmailOptionsValidator>());
        if (string.IsNullOrWhiteSpace(smtpSection[nameof(SmtpEmailOptions.Host)]))
        {
            services.TryAddSingleton<IOtpSender, NoOpOtpSender>();
        }
        else
        {
            services.TryAddSingleton<IOtpSender, SmtpOtpSender>();
        }
    }
}
