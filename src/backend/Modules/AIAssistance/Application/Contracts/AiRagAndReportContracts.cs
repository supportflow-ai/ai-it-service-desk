using ServiceDesk.Modules.AIAssistance.Domain;

namespace ServiceDesk.Modules.AIAssistance.Application.Contracts;

public sealed record RagCitationDto(
    Guid ArticleId,
    string Title,
    string? Section,
    string Snippet,
    double? Score,
    int? Version,
    DateTime? PublishedAt);

public sealed record RagSuggestionView(
    string Outcome,
    string? Answer,
    IReadOnlyList<RagCitationDto> Citations,
    string? Model,
    ConfidenceBand? Confidence,
    double? Score,
    DateTime? GeneratedAt);

public sealed record AiConfidenceBandMetricDto(
    string Band,
    int Total,
    int Accepted,
    int Overridden,
    int Rejected,
    int Pending);

public sealed record AiPerformanceReportDto(
    int TotalAnalyses,
    int SucceededAnalyses,
    int FailedAnalyses,
    int AcceptedCount,
    int OverriddenCount,
    int RejectedCount,
    int PendingCount,
    double AcceptanceRate,
    IReadOnlyList<AiConfidenceBandMetricDto> ByConfidenceBand);
