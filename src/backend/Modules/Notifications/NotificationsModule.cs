using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Notifications.Application.Email;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Application.Reading;
using ServiceDesk.Modules.Notifications.Infrastructure;
using ServiceDesk.Modules.Notifications.Infrastructure.Options;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Notifications;

/// <summary>
/// Điểm vào duy nhất của module Notifications cho composition root (API, Worker).
/// Không đăng ký <c>NotificationEmailWorker</c> trong <see cref="AddNotificationsModule"/>; chỉ <see cref="AddNotificationsWorker"/> đăng ký worker nền.
/// </summary>
public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services) =>
        services.AddNotificationsApplication().AddNotificationsInfrastructure();

    public static IServiceCollection AddNotificationsApplication(this IServiceCollection services)
    {
        services.AddScoped<IGetNotifications, GetNotificationsUseCase>();
        services.AddScoped<IGetUnreadNotificationCount, GetUnreadNotificationCountUseCase>();
        services.AddScoped<IMarkNotificationRead, MarkNotificationReadUseCase>();
        services.AddScoped<IMarkAllNotificationsRead, MarkAllNotificationsReadUseCase>();
        return services;
    }

    public static IServiceCollection AddNotificationsInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<INotificationPublisher, PostgresNotificationPublisher>();
        services.AddScoped<INotificationStore, PostgresNotificationStore>();
        return services;
    }

    /// <summary>
    /// Đăng ký worker nền gửi email từ <c>notification_email_outbox</c> (chỉ gọi từ <c>Hosts/Worker</c>).
    /// Dùng chung section cấu hình <c>Email:Smtp</c> với module Identity.
    /// </summary>
    public static IServiceCollection AddNotificationsWorker(this IServiceCollection services, IConfiguration configuration)
    {
        var smtpSection = configuration.GetSection(NotificationSmtpOptions.SectionName);
        services.AddOptions<NotificationSmtpOptions>().Bind(smtpSection)
            .Validate<IHostEnvironment>((options, environment) =>
                    environment.IsDevelopment() || environment.IsEnvironment("Testing") || options.IsConfigured,
                "Email:Smtp:Host là bắt buộc ngoài Development và Testing; thiếu thì email thông báo sẽ không được gửi.")
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<NotificationSmtpOptions>, NotificationSmtpOptionsValidator>());

        if (string.IsNullOrWhiteSpace(smtpSection[nameof(NotificationSmtpOptions.Host)]))
        {
            services.TryAddSingleton<INotificationEmailSender, NoOpNotificationEmailSender>();
        }
        else
        {
            services.TryAddSingleton<INotificationEmailSender, SmtpNotificationEmailSender>();
        }

        services.TryAddScoped<INotificationEmailOutboxStore, PostgresNotificationEmailOutboxStore>();
        services.TryAddScoped<NotificationEmailProcessor>();
        services.AddHostedService<NotificationEmailWorker>();
        return services;
    }
}
