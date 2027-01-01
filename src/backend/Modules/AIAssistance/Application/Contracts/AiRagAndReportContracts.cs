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
    IReadOnlyList<AiConfidenceBandMetricDto> ByConfidenceBand)
{
    internal static AiPerformanceReportDto FromBandAggregates(int succeeded, IReadOnlyList<AiConfidenceBandMetricDto> bands)
    {
        var total = bands.Sum(band => band.Total);
        var accepted = bands.Sum(band => band.Accepted);
        var overridden = bands.Sum(band => band.Overridden);
        var rejected = bands.Sum(band => band.Rejected);
        var decided = accepted + overridden + rejected;
        return new AiPerformanceReportDto(
            total,
            succeeded,
            total - succeeded,
            accepted,
            overridden,
            rejected,
            bands.Sum(band => band.Pending),
            decided > 0 ? Math.Round((double)accepted / decided * 100.0, 2) : 0.0,
            bands.OrderBy(band => band.Band, StringComparer.Ordinal).ToArray());
    }
}
