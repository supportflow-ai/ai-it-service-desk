using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Ticketing.Application.Conversation;
using ServiceDesk.Modules.Ticketing.Application.Assignment;
using ServiceDesk.Modules.Ticketing.Application.Lifecycle;
using ServiceDesk.Modules.Ticketing.Application.Attachments;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Modules.Ticketing.Application.Sla;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Reports;
using ServiceDesk.Modules.Ticketing.Application.SupportTeams;
using ServiceDesk.Modules.Ticketing.Application.Triage;
using ServiceDesk.Modules.Ticketing.Infrastructure;

namespace ServiceDesk.Modules.Ticketing;

/// <summary>
/// Điểm vào duy nhất của module Ticketing cho composition root (API, Worker).
/// Module tự đăng ký use case và adapter của mình; host chỉ gọi <see cref="AddTicketingModule"/>
/// và <c>MapTicketEndpoints</c>, không cần biết lớp triển khai bên trong.
/// Adapter persistence nhận <c>DbContext</c> dùng chung do host đăng ký (xem ServiceDesk.Platform).
/// </summary>
public static class TicketingModule
{
    /// <summary>Đăng ký toàn bộ module: use case và adapter.</summary>
    public static IServiceCollection AddTicketingModule(this IServiceCollection services) =>
        services.AddTicketingApplication().AddTicketingInfrastructure();

    /// <summary>Đăng ký use case. Mỗi use case là một lớp internal thực hiện một thao tác.</summary>
    public static IServiceCollection AddTicketingApplication(this IServiceCollection services)
    {
        services.AddScoped<ICreateTicket, CreateTicketUseCase>();
        services.AddScoped<IGetMyTickets, GetMyTicketsUseCase>();
        services.AddScoped<IGetTicketDetail, GetTicketDetailUseCase>();
        services.AddScoped<IUpdateTicket, UpdateTicketUseCase>();
        services.AddScoped<IClaimTicket, ClaimTicketUseCase>();
        services.AddScoped<IResolveTicket, ResolveTicketUseCase>();
        services.AddScoped<IReopenTicket, ReopenTicketUseCase>();
        services.AddScoped<IPendingTicket, PendingTicketUseCase>();
        services.AddScoped<IResumeTicket, ResumeTicketUseCase>();
        services.AddScoped<ICloseTicket, CloseTicketUseCase>();
        services.AddScoped<ICancelTicket, CancelTicketUseCase>();
        services.AddScoped<IEvaluateSla, EvaluateSlaUseCase>();
        services.AddScoped<IReconcileAttachments, ReconcileAttachmentsUseCase>();
        services.AddScoped<IGetAgentQueue, GetAgentQueueUseCase>();
        services.AddScoped<IAssignTicket, AssignTicketUseCase>();
        services.AddScoped<IUnassignTicket, UnassignTicketUseCase>();
        services.AddScoped<IAddComment, AddCommentUseCase>();
        services.AddScoped<IAddInternalNote, AddInternalNoteUseCase>();
        services.AddScoped<IGetTicketTimeline, GetTicketTimelineUseCase>();
        services.AddScoped<IGenerateAttachmentUploadUrl, GenerateAttachmentUploadUrlUseCase>();
        services.AddScoped<IGetAttachmentDownloadUrl, GetAttachmentDownloadUrlUseCase>();
        services.AddScoped<IConfirmAttachmentUpload, ConfirmAttachmentUploadUseCase>();
        services.AddScoped<IGetTicketAttachments, GetTicketAttachmentsUseCase>();
        services.AddScoped<Application.Attachments.IDeleteTicketAttachment, Application.Attachments.DeleteTicketAttachmentUseCase>();
        services.AddScoped<Application.Crud.IGetSlaPolicies, Application.Crud.GetSlaPoliciesUseCase>();
        services.AddScoped<IGetSupportTeams, GetSupportTeamsUseCase>();
        services.AddScoped<IGetSupportTeamDetail, GetSupportTeamDetailUseCase>();
        services.AddScoped<IAddTeamMember, AddTeamMemberUseCase>();
        services.AddScoped<IRemoveTeamMember, RemoveTeamMemberUseCase>();
        services.AddScoped<ITriageTicket, TriageTicketUseCase>();
        services.AddScoped<ITicketTriageBridge, TicketTriageBridge>();
        services.AddScoped<ITransferTicket, TransferTicketUseCase>();
        services.AddScoped<ICreateSupportTeam, CreateSupportTeamUseCase>();
        services.AddScoped<IUpdateSupportTeam, UpdateSupportTeamUseCase>();
        services.AddScoped<IGetCategoryRoutingRules, GetCategoryRoutingRulesUseCase>();
        services.AddScoped<IUpsertCategoryRoutingRule, UpsertCategoryRoutingRuleUseCase>();
        services.AddScoped<IDeleteCategoryRoutingRule, DeleteCategoryRoutingRuleUseCase>();
        services.AddScoped<IGetTicketCategories, GetTicketCategoriesUseCase>();
        services.AddScoped<IGetSlaPerformanceReport, GetSlaPerformanceReportUseCase>();
        services.AddScoped<IGetTicketDistributionReport, GetTicketDistributionReportUseCase>();
        services.AddScoped<Application.Reports.IExportReport, Application.Reports.ExportReportUseCase>();
        services.AddScoped<Application.Crud.IGetSimilarTickets, Application.Crud.GetSimilarTicketsUseCase>();
        return services;
    }

    /// <summary>Đăng ký adapter PostgreSQL cho các cổng dữ liệu của Ticketing.</summary>
    public static IServiceCollection AddTicketingInfrastructure(this IServiceCollection services)
    {
        services.AddOptions<AttachmentScanningOptions>()
            .BindConfiguration("Attachments:MalwareScanning")
            .Validate(
                options => options.Port is >= 1 and <= 65535 &&
                        options.Host.Length <= 253 &&
                        options.MaxConcurrentScans is >= 1 and <= 100,
                "Invalid attachment scanner configuration.")
            .ValidateOnStart();
        services.AddSingleton<IAttachmentScanner, ClamAvAttachmentScanner>();
        services.AddScoped<ITicketWriter, PostgresTicketWriter>();
        services.AddScoped<ITicketTransactionScope, PostgresTicketTransactionScope>();
        services.AddScoped<ITicketQueries, PostgresTicketQueries>();
        services.AddScoped<IPurgeConversationReceipts, PostgresReceiptPurge>();
        services.AddScoped<ITicketTimelineStore, PostgresTicketTimelineStore>();
        services.AddScoped<ITicketAttachmentStore, PostgresTicketAttachmentStore>();
        services.AddScoped<IAttachmentReconciliationStore, PostgresAttachmentReconciliationStore>();
        services.AddScoped<ISlaEvaluationGateway, PostgresSlaEvaluationAdapter>();
        services.AddScoped<IAgentDirectory, AgentDirectory>();
        services.AddScoped<ISupportTeamMembershipReader, PostgresSupportTeamMembershipReader>();
        services.AddScoped<ISupportTeamStore, PostgresSupportTeamStore>();
        services.AddScoped<ICategoryRoutingStore, PostgresCategoryRoutingStore>();
        services.AddScoped<ITicketReportQueries, PostgresTicketReportQueries>();
        return services;
    }
}
