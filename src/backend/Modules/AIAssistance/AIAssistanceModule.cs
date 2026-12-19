using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;
using ServiceDesk.Modules.AIAssistance.Application.Triage;
using ServiceDesk.Modules.AIAssistance.Infrastructure;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.Knowledge.Application.Contracts;

namespace ServiceDesk.Modules.AIAssistance;

/// <summary>
/// Điểm vào duy nhất của module AIAssistance cho composition root.
/// Chỉ bật adapter HTTP khi được cấu hình; mặc định giữ NoOp cho môi trường chưa nối AI.
/// </summary>
public static class AIAssistanceModule
{
    /// <summary>Đăng ký toàn bộ module: use case và adapter.</summary>
    public static IServiceCollection AddAIAssistanceModule(this IServiceCollection services, IConfiguration? configuration = null) =>
        services.AddAIAssistanceApplication().AddAIAssistanceInfrastructure(configuration);

    /// <summary>Đăng ký các use case của AIAssistance.</summary>
    public static IServiceCollection AddAIAssistanceApplication(this IServiceCollection services)
    {
        services.AddScoped<IRequestAiTriage, RequestAiTriageUseCase>();
        services.AddScoped<IGetTicketTriage, GetTicketTriageUseCase>();
        services.AddScoped<IDecideAiTriage, DecideAiTriageUseCase>();
        services.AddScoped<IClassifyDraft, ClassifyDraftUseCase>();
        services.AddScoped<IGetTicketRagSuggestions, GetTicketRagSuggestionsUseCase>();
        services.AddScoped<IProcessKnowledgeIndexJobs, ProcessKnowledgeIndexJobsUseCase>();
        services.AddScoped<Application.Reports.IGetAiPerformanceReport, Application.Reports.GetAiPerformanceReportUseCase>();
        return services;
    }

    /// <summary>Đăng ký adapter phân loại (HTTP hoặc NoOp theo <c>Ai:Enabled</c>), embedding và kho PostgreSQL (host phải gọi <c>AddPersistence</c>).</summary>
    public static IServiceCollection AddAIAssistanceInfrastructure(this IServiceCollection services, IConfiguration? configuration = null)
    {
        var section = configuration?.GetSection(AiOptions.SectionName);
        var options = services.AddOptions<AiOptions>();
        if (section is not null) options.Bind(section);
        options.Validate(value => value.IsValid(), "Cấu hình Ai không hợp lệ: cần origin HTTP(S), token S2S và timeout 1–30 giây.").ValidateOnStart();
        services.AddSingleton<ClassificationCircuit>();
        services.AddHttpClient<HttpTicketClassificationService>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<NoOpTicketClassificationService>();
        services.AddScoped<ITicketClassificationService>(sp => sp.GetRequiredService<IOptions<AiOptions>>().Value.Enabled
            ? sp.GetRequiredService<HttpTicketClassificationService>() : sp.GetRequiredService<NoOpTicketClassificationService>());
        AddKnowledgeRagInfrastructure(services, configuration);
        services.AddScoped<PostgresAiAnalysisStore>();
        services.AddScoped<IAiAnalysisStore>(sp => sp.GetRequiredService<PostgresAiAnalysisStore>());
        services.AddScoped<IAiPerformanceReportReader>(sp => sp.GetRequiredService<PostgresAiAnalysisStore>());
        return services;
    }

    /// <summary>
    /// Đăng ký chỉ pipeline chỉ mục Knowledge/RAG cho host Worker (không đăng ký bộ phân loại phiếu).
    /// </summary>
    public static IServiceCollection AddAIAssistanceRagWorker(this IServiceCollection services, IConfiguration? configuration = null)
    {
        var aiSection = configuration?.GetSection(AiOptions.SectionName);
        var aiOptions = services.AddOptions<AiOptions>();
        if (aiSection is not null) aiOptions.Bind(aiSection);
        aiOptions.Validate(value => value.IsValid(), "Cấu hình Ai không hợp lệ: cần origin HTTP(S), token S2S và timeout 1–30 giây.").ValidateOnStart();

        services.TryAddScoped<IProcessKnowledgeIndexJobs, ProcessKnowledgeIndexJobsUseCase>();
        AddKnowledgeRagInfrastructure(services, configuration);
        return services;
    }

    private static void AddKnowledgeRagInfrastructure(IServiceCollection services, IConfiguration? configuration)
    {
        var kiSection = configuration?.GetSection(KnowledgeIndexOptions.SectionName);
        var kiOptions = services.AddOptions<KnowledgeIndexOptions>();
        if (kiSection is not null) kiOptions.Bind(kiSection);
        kiOptions.Validate<IOptions<AiOptions>>(
            (value, ai) => value.IsValid(ai.Value),
            "Cấu hình KnowledgeIndex không hợp lệ: cần origin HTTP(S), token S2S >= 32 ký tự và timeout 1–120 giây.")
            .ValidateOnStart();

        services.TryAddSingleton<RagCircuit>();
        services.AddHttpClient<HttpEmbeddingService>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<HttpRagSynthesizer>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddSingleton<NoOpEmbeddingService>();
        services.TryAddSingleton<NoOpKnowledgeIndexClient>();
        services.TryAddSingleton<NoOpRagSynthesizer>();
        services.TryAddScoped<IEmbeddingService>(sp =>
            sp.GetRequiredService<IOptions<KnowledgeIndexOptions>>().Value.Resolve(sp.GetRequiredService<IOptions<AiOptions>>().Value).Enabled
                ? sp.GetRequiredService<HttpEmbeddingService>()
                : sp.GetRequiredService<NoOpEmbeddingService>());
        services.TryAddScoped<IKnowledgeIndexClient>(sp =>
            sp.GetRequiredService<IOptions<KnowledgeIndexOptions>>().Value.Resolve(sp.GetRequiredService<IOptions<AiOptions>>().Value).Enabled
                ? sp.GetRequiredService<HttpEmbeddingService>()
                : sp.GetRequiredService<NoOpKnowledgeIndexClient>());
        services.TryAddScoped<IRagSynthesizer>(sp =>
            sp.GetRequiredService<IOptions<KnowledgeIndexOptions>>().Value.Resolve(sp.GetRequiredService<IOptions<AiOptions>>().Value).Enabled
                ? sp.GetRequiredService<HttpRagSynthesizer>()
                : sp.GetRequiredService<NoOpRagSynthesizer>());
        services.TryAddScoped<PostgresKnowledgeIndexStore>();
        services.TryAddScoped<IKnowledgeIndexStore>(sp => sp.GetRequiredService<PostgresKnowledgeIndexStore>());
        services.TryAddScoped<IKnowledgeVectorSearch>(sp => sp.GetRequiredService<PostgresKnowledgeIndexStore>());
        services.AddScoped<IKnowledgeIndexTrigger>(sp => sp.GetRequiredService<PostgresKnowledgeIndexStore>());
    }
}
