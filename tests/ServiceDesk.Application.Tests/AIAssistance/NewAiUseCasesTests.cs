using FluentAssertions;
using Moq;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;
using ServiceDesk.Modules.AIAssistance.Application.Reports;
using ServiceDesk.Modules.AIAssistance.Application.Triage;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.AIAssistance;

public class NewAiUseCasesTests
{
    [Fact]
    public async Task ClassifyDraft_ValidInput_ReturnsRequesterProjection()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Requester));
        var classifier = new Mock<ITicketClassificationService>();
        classifier.Setup(c => c.ClassifyAsync(It.IsAny<TriageRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TriageResult.Success(
                TicketCategory.VPN,
                Impact.High,
                Urgency.High,
                categoryScore: 0.88));

        var sut = new ClassifyDraftUseCase(user, classifier.Object);
        var result = await sut.ExecuteAsync(new("Lỗi VPN", "Không kết nối được VPN công ty"));

        result.Outcome.Should().Be(TriageOutcome.Success);
        result.SuggestedCategory.Should().Be(TicketCategory.VPN);
        result.CategoryConfidence.Should().Be(ConfidenceBand.High);
    }

    [Fact]
    public async Task ClassifyDraft_BlankTitle_ThrowsArgumentException()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Requester));
        var sut = new ClassifyDraftUseCase(user, Mock.Of<ITicketClassificationService>());

        await Assert.ThrowsAsync<ArgumentException>(() => sut.ExecuteAsync(new("   ", "Mô tả hợp lệ")));
    }

    [Fact]
    public async Task ClassifyDraft_UnauthenticatedActor_ThrowsBeforeClassifying()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => !u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Requester));
        var classifier = new Mock<ITicketClassificationService>(MockBehavior.Strict);
        var sut = new ClassifyDraftUseCase(user, classifier.Object);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.ExecuteAsync(new("Lỗi VPN", "Không kết nối được VPN công ty")));
    }

    [Fact]
    public async Task GetTicketRagSuggestions_RequesterRole_ThrowsUnauthorized()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Requester));
        var sut = new GetTicketRagSuggestionsUseCase(
            Mock.Of<ITicketTriageBridge>(),
            Mock.Of<IEmbeddingService>(),
            Mock.Of<IKnowledgeVectorSearch>(),
            Mock.Of<IRagSynthesizer>(),
            Mock.Of<IKnowledgeIndexClient>(),
            user,
            Mock.Of<IClock>());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.ExecuteAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task GetAiPerformanceReport_AgentRole_DelegatesToReader()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Agent));
        var expected = new AiPerformanceReportDto(10, 9, 1, 6, 2, 1, 1, 66.67, []);
        var reader = new Mock<IAiPerformanceReportReader>();
        reader.Setup(r => r.GetPerformanceReportAsync(null, null, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var sut = new GetAiPerformanceReportUseCase(reader.Object, user);
        var actual = await sut.ExecuteAsync(new(null, null));

        actual.Should().BeSameAs(expected);
    }

    [Fact]
    public void AiPerformanceReport_EmptyAggregatesReturnZeroRateAndNoBands()
    {
        var report = AiPerformanceReportDto.FromBandAggregates(0, []);

        Assert.Equal(0, report.TotalAnalyses);
        Assert.Equal(0, report.SucceededAnalyses);
        Assert.Equal(0, report.FailedAnalyses);
        Assert.Equal(0, report.AcceptanceRate);
        Assert.Empty(report.ByConfidenceBand);
    }

    [Fact]
    public void AiPerformanceReport_CalculatesDecisionsAcrossBands()
    {
        var report = AiPerformanceReportDto.FromBandAggregates(2,
        [
            new AiConfidenceBandMetricDto("Medium", 2, 1, 0, 0, 1),
            new AiConfidenceBandMetricDto("High", 2, 1, 1, 0, 0)
        ]);

        Assert.Equal(4, report.TotalAnalyses);
        Assert.Equal(2, report.SucceededAnalyses);
        Assert.Equal(2, report.FailedAnalyses);
        Assert.Equal(2, report.AcceptedCount);
        Assert.Equal(1, report.OverriddenCount);
        Assert.Equal(0, report.RejectedCount);
        Assert.Equal(1, report.PendingCount);
        Assert.Equal(66.67, report.AcceptanceRate);
        Assert.Equal(new[] { "High", "Medium" }, report.ByConfidenceBand.Select(band => band.Band));
    }
}
