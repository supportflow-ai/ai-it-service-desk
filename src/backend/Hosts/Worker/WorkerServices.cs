using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Platform;
using ServiceDesk.Modules.AIAssistance;
using ServiceDesk.Modules.Identity;
using ServiceDesk.Modules.Knowledge;
using ServiceDesk.Modules.Notifications;
using ServiceDesk.Modules.Ticketing;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Worker;

/// <summary>
/// Đăng ký các dịch vụ phụ thuộc cần thiết cho Background Worker:
/// - Không phụ thuộc HttpContext (dùng AnonymousCurrentUser).
/// - Chỉ đăng ký các module nghiệp vụ và hạ tầng phục vụ tác vụ ngầm.
/// </summary>
public static class WorkerServices
{
    public static IServiceCollection AddWorkerServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPersistence(configuration);
        services.AddStorage(configuration);
        services.AddClock();
        // Worker chạy PasswordResetQueueProcessor nên cần đầy đủ kho Identity và danh bạ người dùng.
        services.AddIdentityStores();
        services.AddIdentityWorker(configuration);
        services.AddKnowledgeModule();
        services.AddNotificationsModule();
        services.AddNotificationsWorker(configuration);
        services.AddAIAssistanceRagWorker(configuration);
        services.AddTicketingModule();
        services.AddScoped<ICurrentUser, AnonymousCurrentUser>();
        if (configuration.GetValue("Receipts:CleanupEnabled", true))
            services.AddHostedService<ReceiptCleanupWorker>();
        services.AddHostedService<SlaEvaluationWorker>();
        services.AddOptions<AttachmentReconciliationOptions>().Bind(configuration.GetSection("Attachments"))
            .Validate(options => options.OrphanRetentionHours is null or >= 1 and <= 8760, "Invalid attachment retention.")
            .ValidateOnStart();
        services.AddHostedService<AttachmentReconciliationWorker>();
        services.AddHostedService<KnowledgeIndexingWorker>();
        services.AddOptions<WorkerHeartbeatOptions>().Bind(configuration.GetSection(WorkerHeartbeatOptions.SectionName))
            .Validate(WorkerHeartbeatOptions.IsValid,
                "Worker:HeartbeatIntervalSeconds phải từ 1 đến 60; Worker:HeartbeatPath null/rỗng dùng mặc định, nếu đặt phải là đường dẫn tuyệt đối không whitespace, không NUL, không .., không trailing separator hoặc symlink.")
            .ValidateOnStart();
        services.AddHostedService<WorkerHeartbeatService>();
        return services;
    }
}
