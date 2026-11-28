using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.Reports;

public record GetReportQuery(DateTime? From = null, DateTime? To = null, Guid? TeamId = null);

public interface IGetSlaPerformanceReport
{
    Task<SlaPerformanceReportDto> ExecuteAsync(GetReportQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetSlaPerformanceReportUseCase(
    ITicketReportQueries reportQueries,
    ISupportTeamMembershipReader membershipReader,
    ICurrentUser currentUser) : IGetSlaPerformanceReport
{
    public async Task<SlaPerformanceReportDto> ExecuteAsync(GetReportQuery query, CancellationToken cancellationToken = default)
    {
        var scope = await ReportAccess.RequireScopeAsync(currentUser, membershipReader, query.TeamId,
            "Chỉ nhân viên hỗ trợ hoặc quản trị viên mới có quyền xem báo cáo hiệu suất.", cancellationToken);
        var (from, to) = ReportAccess.UtcRange(query.From, query.To);

        return await reportQueries.GetSlaPerformanceAsync(scope, from, to, query.TeamId, cancellationToken);
    }
}
