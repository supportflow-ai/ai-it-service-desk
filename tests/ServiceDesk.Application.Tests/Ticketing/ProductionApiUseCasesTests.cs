using System.Globalization;
using System.Text;
using FluentAssertions;
using Moq;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.DeleteAttachment;
using ServiceDesk.Modules.Ticketing.Application.GetSlaPolicies;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Reports;
using ServiceDesk.Modules.Ticketing.Application.SimilarTickets;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public class ProductionApiUseCasesTests
{
    [Fact]
    public async Task GetSlaPolicies_ReturnsAllFourPriorities()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Agent));
        var sut = new GetSlaPoliciesUseCase(user);

        var result = await sut.ExecuteAsync();

        result.Select(p => p.Priority).Should().Equal("P1", "P2", "P3", "P4");
    }

    [Fact]
    public async Task ExportReport_DistributionCsv_IncludesBomAndEscapesFormulaInjection()
    {
        var actorId = Guid.NewGuid().ToString();
        var admin = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Admin));
        var clock = Mock.Of<IClock>(c => c.UtcNow == new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var distReport = new Mock<IGetTicketDistributionReport>();
        distReport.Setup(r => r.ExecuteAsync(It.IsAny<GetReportQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketDistributionReportDto(
                new Dictionary<string, int> { ["=CMD()"] = 3 },
                new Dictionary<string, int> { ["P1"] = 2 },
                new Dictionary<string, int> { ["NET"] = 1 },
                []));

        var sut = new ExportReportUseCase(Mock.Of<IGetSlaPerformanceReport>(), distReport.Object, admin, clock);
        var file = await sut.ExecuteAsync(new("distribution", null, null, null));

        file.ContentType.Should().Contain("text/csv");
        file.Content.Take(3).Should().Equal(Encoding.UTF8.GetPreamble());
        var csv = Encoding.UTF8.GetString(file.Content, 3, file.Content.Length - 3);
        csv.Should().Contain("'=CMD()");
    }

    [Fact]
    public async Task ExportReport_SlaCsv_UsesInvariantDecimalSeparatorUnderCommaCulture()
    {
        var actorId = Guid.NewGuid().ToString();
        var admin = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Admin));
        var clock = Mock.Of<IClock>(c => c.UtcNow == new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var slaReport = new Mock<IGetSlaPerformanceReport>();
        slaReport.Setup(r => r.ExecuteAsync(It.IsAny<GetReportQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SlaPerformanceReportDto(10, 8, 1, 95.5, 2, 80.25, 12.5, 45.75));

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
            var sut = new ExportReportUseCase(slaReport.Object, Mock.Of<IGetTicketDistributionReport>(), admin, clock);
            var file = await sut.ExecuteAsync(new("sla", null, null, null));
            var csv = Encoding.UTF8.GetString(file.Content, 3, file.Content.Length - 3);
            csv.Should().Contain("FirstResponseComplianceRate,95.5");
            csv.Should().Contain("AverageMttrMinutes,45.75");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task DeleteTicketAttachment_NonOwnerNonAdmin_ThrowsUnauthorized()
    {
        var actorId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId.ToString() && u.IsInRole(RoleNames.Requester));

        var ticketQueries = new Mock<ITicketQueries>();
        ticketQueries.Setup(q => q.GetByIdAsync(ticketId, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketDto(ticketId, "TK-001", "Title", "Desc", "NET", 0, DateTime.UtcNow, RequesterId: actorId));

        var store = new Mock<ITicketAttachmentStore>();
        store.Setup(s => s.GetByIdAsync(attachmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketAttachmentDto(attachmentId, ticketId, "file.png", 100, "image/png", "k", Guid.NewGuid(), DateTime.UtcNow));

        var sut = new DeleteTicketAttachmentUseCase(ticketQueries.Object, store.Object, Mock.Of<IObjectStorageService>(), user);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.ExecuteAsync(new(ticketId, attachmentId)));
    }

    [Fact]
    public async Task GetSimilarTickets_RanksByTitleTokenOverlap()
    {
        var agentId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var other1 = Guid.NewGuid();
        var other2 = Guid.NewGuid();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == agentId.ToString() && u.IsInRole(RoleNames.Agent));

        var queries = new Mock<ITicketQueries>();
        queries.Setup(q => q.GetByIdAsync(ticketId, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketDto(ticketId, "TK-100", "Không kết nối được VPN", "Desc", "NET", 0, DateTime.UtcNow));
        queries.Setup(q => q.GetAgentQueueAsync(agentId, It.IsAny<TicketReadScope>(), null, "NET", null, null, false, 1, 25, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedTicketResult(
                [
                    new TicketDto(other1, "TK-101", "Hỏng máy in", "Desc", "NET", 0, DateTime.UtcNow),
                    new TicketDto(other2, "TK-102", "Lỗi VPN không kết nối được", "Desc", "NET", 0, DateTime.UtcNow.AddMinutes(-5)),
                ],
                2, 1, 25));

        var sut = new GetSimilarTicketsUseCase(queries.Object, user);
        var result = await sut.ExecuteAsync(new(ticketId, 5));

        result.First().Id.Should().Be(other2);
    }
}
