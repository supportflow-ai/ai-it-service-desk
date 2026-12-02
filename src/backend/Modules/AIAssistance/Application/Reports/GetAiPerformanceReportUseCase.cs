using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.AIAssistance.Application.Reports;

public sealed record GetAiPerformanceReportQuery(DateTime? FromUtc, DateTime? ToUtc);

public interface IGetAiPerformanceReport
{
    Task<AiPerformanceReportDto> ExecuteAsync(GetAiPerformanceReportQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetAiPerformanceReportUseCase(
    IAiPerformanceReportReader reportReader,
    ICurrentUser currentUser) : IGetAiPerformanceReport
{
    public Task<AiPerformanceReportDto> ExecuteAsync(
        GetAiPerformanceReportQuery query,
        CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Agent) && !currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới được xem báo cáo hiệu quả AI.");

        return reportReader.GetPerformanceReportAsync(query.FromUtc, query.ToUtc, cancellationToken);
    }
}
