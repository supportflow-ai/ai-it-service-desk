using System.Text;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.Reports;

public sealed record ExportReportQuery(string Type, DateTime? From, DateTime? To, Guid? TeamId);
public sealed record ExportReportResult(string FileName, string ContentType, byte[] Content);

public interface IExportReport
{
    Task<ExportReportResult> ExecuteAsync(ExportReportQuery query, CancellationToken cancellationToken = default);
}

internal sealed class ExportReportUseCase(
    IGetSlaPerformanceReport getSlaReport,
    IGetTicketDistributionReport getDistributionReport,
    ICurrentUser currentUser,
    IClock clock) : IExportReport
{
    public async Task<ExportReportResult> ExecuteAsync(
        ExportReportQuery query,
        CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ quản trị viên mới được xuất báo cáo.");

        var type = (query.Type ?? "sla").Trim().ToLowerInvariant();
        var sb = new StringBuilder();
        var stamp = clock.UtcNow.ToString("yyyyMMdd-HHmmss");

        switch (type)
        {
            case "sla":
            {
                var report = await getSlaReport.ExecuteAsync(new(query.From, query.To, query.TeamId), cancellationToken);
                sb.AppendLine("Metric,Value");
                sb.AppendLine(FormattableString.Invariant($"TotalTickets,{report.TotalTickets}"));
                sb.AppendLine(FormattableString.Invariant($"ResolvedTickets,{report.ResolvedTickets}"));
                sb.AppendLine(FormattableString.Invariant($"FirstResponseBreachedCount,{report.FirstResponseBreachedCount}"));
                sb.AppendLine(FormattableString.Invariant($"FirstResponseComplianceRate,{report.FirstResponseComplianceRate}"));
                sb.AppendLine(FormattableString.Invariant($"ResolutionBreachedCount,{report.ResolutionBreachedCount}"));
                sb.AppendLine(FormattableString.Invariant($"ResolutionComplianceRate,{report.ResolutionComplianceRate}"));
                sb.AppendLine(FormattableString.Invariant($"AverageMttaMinutes,{report.AverageMttaMinutes}"));
                sb.AppendLine(FormattableString.Invariant($"AverageMttrMinutes,{report.AverageMttrMinutes}"));
                return BuildCsv($"sla-report-{stamp}.csv", sb.ToString());
            }
            case "distribution":
            {
                var report = await getDistributionReport.ExecuteAsync(new(query.From, query.To, query.TeamId), cancellationToken);
                sb.AppendLine("Dimension,Key,Count");
                foreach (var kv in report.ByStatus) sb.AppendLine($"Status,{EscapeCsv(kv.Key)},{kv.Value}");
                foreach (var kv in report.ByPriority) sb.AppendLine($"Priority,{EscapeCsv(kv.Key)},{kv.Value}");
                foreach (var kv in report.ByCategory) sb.AppendLine($"Category,{EscapeCsv(kv.Key)},{kv.Value}");
                return BuildCsv($"ticket-distribution-{stamp}.csv", sb.ToString());
            }
            default:
                throw new ArgumentException("Loại báo cáo không hợp lệ. Chỉ hỗ trợ 'sla' hoặc 'distribution'.");
        }
    }

    private static ExportReportResult BuildCsv(string fileName, string csvBody)
    {
        var bom = Encoding.UTF8.GetPreamble();
        var payload = Encoding.UTF8.GetBytes(csvBody);
        var bytes = new byte[bom.Length + payload.Length];
        Buffer.BlockCopy(bom, 0, bytes, 0, bom.Length);
        Buffer.BlockCopy(payload, 0, bytes, bom.Length, payload.Length);
        return new ExportReportResult(fileName, "text/csv; charset=utf-8", bytes);
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var safe = value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return safe.Contains(',') || safe.Contains('"') || safe.Contains('\n') || safe.Contains('\r')
            ? $"\"{safe.Replace("\"", "\"\"")}\""
            : safe;
    }
}
