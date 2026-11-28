using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.Reports;

public interface IGetTicketDistributionReport
{
    Task<TicketDistributionReportDto> ExecuteAsync(GetReportQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetTicketDistributionReportUseCase(
    ITicketReportQueries reportQueries,
    ISupportTeamMembershipReader membershipReader,
    ICurrentUser currentUser) : IGetTicketDistributionReport
{
    public async Task<TicketDistributionReportDto> ExecuteAsync(GetReportQuery query, CancellationToken cancellationToken = default)
    {
        var scope = await ReportAccess.RequireScopeAsync(currentUser, membershipReader, query.TeamId,
            "Chỉ nhân viên hỗ trợ hoặc quản trị viên mới có quyền xem báo cáo phân bố vé.", cancellationToken);
        var (from, to) = ReportAccess.UtcRange(query.From, query.To);

        return await reportQueries.GetDistributionAsync(scope, from, to, query.TeamId, cancellationToken);
    }
}
