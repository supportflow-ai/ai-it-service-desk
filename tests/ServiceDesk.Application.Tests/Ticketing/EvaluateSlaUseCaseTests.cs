using Moq;
using ServiceDesk.Modules.Ticketing.Application.Sla;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class EvaluateSlaUseCaseTests
{
    private readonly Mock<ISlaEvaluationGateway> _gateway = new(MockBehavior.Strict);
    private readonly Mock<IClock> _clock = new();
    private readonly DateTimeOffset _baseTime = new(2026, 11, 17, 10, 0, 0, TimeSpan.Zero);

    public EvaluateSlaUseCaseTests()
    {
        _clock.SetupGet(c => c.UtcNow).Returns(_baseTime);
    }

    private Ticket CreateTicketWithSla(DateTime createdAt, Priority priority = Priority.P3)
    {
        var ticket = Ticket.Create(Guid.NewGuid(), "Title test", "Description test at least 10 chars", TicketCategories.VPN, createdAt);
        ticket.InitializeSla(PrioritySlaTargets.GetFor(priority), createdAt);
        return ticket;
    }

    [Fact]
    public void EvaluateSlaBreach_BeforeDeadline_DoesNotBreach()
    {
        // Target P3: First Response 240m (4h), Resolution 1440m (24h)
        var createdAt = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(createdAt);

        // Đánh giá tại mốc +239 phút (chưa đến hạn)
        var evalTime = createdAt.AddMinutes(239);
        var changed = ticket.EvaluateSlaBreach(evalTime);

        Assert.False(changed);
        Assert.False(ticket.FirstResponseBreached);
        Assert.False(ticket.ResolutionBreached);
    }

    [Fact]
    public void EvaluateSlaBreach_AtExactDeadline_DoesNotBreach_E_Equals_T()
    {
        // Quy tắc: E = T vẫn trong hạn, chưa breach
        var createdAt = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(createdAt);

        // Đánh giá đúng mốc +240 phút
        var evalTime = createdAt.AddMinutes(240);
        var changed = ticket.EvaluateSlaBreach(evalTime);

        Assert.False(changed);
        Assert.False(ticket.FirstResponseBreached);
        Assert.False(ticket.ResolutionBreached);
    }

    [Fact]
    public void EvaluateSlaBreach_AfterDeadline_Breaches_E_Greater_Than_T()
    {
        // Quy tắc: E > T là breach
        var createdAt = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(createdAt);

        // Đánh giá tại mốc +240 phút và 1 microsecond (vượt quá hạn)
        var evalTime = createdAt.AddMinutes(240).AddTicks(10);
        var changed = ticket.EvaluateSlaBreach(evalTime);

        Assert.True(changed);
        Assert.True(ticket.FirstResponseBreached);
        Assert.False(ticket.ResolutionBreached); // Resolution chưa đến hạn 1440m
    }

    [Fact]
    public void EvaluateSlaBreach_ResolutionBreach_WhenElapsedExceedsTarget()
    {
        var createdAt = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(createdAt);

        // Phản hồi lúc 1h (không breach first response)
        ticket.RecordFirstResponse(createdAt.AddHours(1));

        // Đánh giá tại mốc 1440m + 1s -> Resolution breach
        var evalTime = createdAt.AddMinutes(1440).AddSeconds(1);
        var changed = ticket.EvaluateSlaBreach(evalTime);

        Assert.True(changed);
        Assert.False(ticket.FirstResponseBreached);
        Assert.True(ticket.ResolutionBreached);
    }

    [Fact]
    public void EvaluateSlaBreach_InPendingUser_FirstResponseCanBreach_WhileResolutionIsPaused()
    {
        var createdAt = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(createdAt);
        ticket.Claim(Guid.NewGuid(), createdAt.AddMinutes(10));

        // Tạm dừng sau 30 phút làm việc
        ticket.MarkPending(TicketStatus.PendingUser, createdAt.AddMinutes(30));

        // Đánh giá tại mốc +5 tiếng (300 phút) sau tạo
        // First Response: không pause, 300m > 240m -> Breach!
        // Resolution: đã pause tại 30 phút làm việc -> 30m < 1440m -> KHÔNG breach!
        var evalTime = createdAt.AddMinutes(300);
        var changed = ticket.EvaluateSlaBreach(evalTime);

        Assert.True(changed);
        Assert.True(ticket.FirstResponseBreached);
        Assert.False(ticket.ResolutionBreached);
        Assert.Equal(TimeSpan.FromMinutes(30), ticket.ResolutionAccumulatedDuration);
    }

    [Fact]
    public void EvaluateSlaBreach_CompletedOrCancelledOrLegacy_DoesNotBreach()
    {
        var createdAt = _baseTime.UtcDateTime;

        // Legacy ticket không áp dụng SLA
        var legacyTicket = Ticket.Create(Guid.NewGuid(), "Legacy", "Legacy description long enough", TicketCategories.VPN, createdAt);
        var legacyChanged = legacyTicket.EvaluateSlaBreach(createdAt.AddDays(10));
        Assert.False(legacyChanged);
        Assert.False(legacyTicket.FirstResponseBreached);
        Assert.False(legacyTicket.ResolutionBreached);

        // Cancelled ticket
        var cancelledTicket = CreateTicketWithSla(createdAt);
        cancelledTicket.Cancel(createdAt.AddMinutes(30));
        var cancelChanged = cancelledTicket.EvaluateSlaBreach(createdAt.AddDays(10));
        Assert.False(cancelChanged);
    }

    [Fact]
    public async Task ExecuteAsync_KeysetPagination_TraversesMultipleBatches_AndUpdatesBreachedOnly()
    {
        var now = _baseTime.UtcDateTime;
        _clock.SetupGet(c => c.UtcNow).Returns(_baseTime);

        // Batch 1: 2 ticket (ticket 1 breach, ticket 2 chưa breach)
        var t1 = CreateTicketWithSla(now.AddHours(-5)); // > 4h -> breach FR
        var t2 = CreateTicketWithSla(now.AddHours(-1)); // 1h < 4h -> no breach
        // Batch 2: 1 ticket (breach resolution)
        var t3 = CreateTicketWithSla(now.AddHours(-30)); // > 24h -> breach FR and Res

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Ticket> { t1, t2 });

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(t2.Id, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Ticket> { t3 });

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(t3.Id, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Ticket>()); // Hết

        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(t1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(t3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var useCase = new EvaluateSlaUseCase(_gateway.Object, _clock.Object, batchSize: 2);
        var result = await useCase.ExecuteAsync();

        Assert.Equal(3, result.ProcessedCount);
        Assert.Equal(2, result.UpdatedCount);
        Assert.Equal(0, result.ConflictCount);

        _gateway.Verify(g => g.UpdateBreachedMarkersAsync(t1, It.IsAny<CancellationToken>()), Times.Once);
        _gateway.Verify(g => g.UpdateBreachedMarkersAsync(t2, It.IsAny<CancellationToken>()), Times.Never);
        _gateway.Verify(g => g.UpdateBreachedMarkersAsync(t3, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WhenConflictOccurs_TracksConflictAndContinues()
    {
        var now = _baseTime.UtcDateTime;
        _clock.SetupGet(c => c.UtcNow).Returns(_baseTime);

        var t1 = CreateTicketWithSla(now.AddHours(-5));
        var t2 = CreateTicketWithSla(now.AddHours(-5));

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Ticket> { t1, t2 });

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(t2.Id, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Ticket>());

        // t1 bị conflict (ví dụ concurrency xmin), t2 thành công
        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(t1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(t2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var useCase = new EvaluateSlaUseCase(_gateway.Object, _clock.Object);
        var result = await useCase.ExecuteAsync();

        Assert.Equal(2, result.ProcessedCount);
        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal(1, result.ConflictCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ThrowsOperationCanceledException()
    {
        var now = _baseTime.UtcDateTime;
        _clock.SetupGet(c => c.UtcNow).Returns(_baseTime);

        var t1 = CreateTicketWithSla(now.AddHours(-5));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, EvaluateSlaUseCase.DefaultBatchSize, cts.Token))
            .ReturnsAsync(new List<Ticket> { t1 });

        var useCase = new EvaluateSlaUseCase(_gateway.Object, _clock.Object);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => useCase.ExecuteAsync(cts.Token));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public async Task InvalidBatchSizeIsRejectedBeforeReading(int batchSize)
    {
        var useCase = new EvaluateSlaUseCase(_gateway.Object, _clock.Object, batchSize);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => useCase.ExecuteAsync());
        _gateway.Verify(g => g.GetActiveSlaTicketsBatchAsync(It.IsAny<Guid?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationAfterTheLastWriteDoesNotReturnSuccess(int batchSize)
    {
        using var cancellation = new CancellationTokenSource();
        var ticket = CreateTicketWithSla(_baseTime.UtcDateTime.AddHours(-5));
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, batchSize, cancellation.Token)).ReturnsAsync(new[] { ticket });
        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(ticket, cancellation.Token))
            .Callback(() => cancellation.Cancel()).ReturnsAsync(true);
        var useCase = new EvaluateSlaUseCase(_gateway.Object, _clock.Object, batchSize);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => useCase.ExecuteAsync(cancellation.Token));
    }

    [Fact]
    public async Task ExecuteAsync_EnqueuesSlaAtRiskWhenRunningClockHasTwentyPercentOrLessRemaining()
    {
        var now = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(now.AddMinutes(-200));
        ticket.Claim(Guid.NewGuid(), now.AddMinutes(-190));
        var publisher = new Mock<INotificationPublisher>();
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { ticket });
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(ticket.Id, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Ticket>());

        await new EvaluateSlaUseCase(_gateway.Object, _clock.Object, notificationPublisher: publisher.Object).ExecuteAsync();

        publisher.Verify(p => p.EnqueueAsync(It.Is<IReadOnlyCollection<NotificationDispatch>>(items =>
            items.Count == 1 && items.Single().EventType == "SlaAtRisk" &&
            items.Single().DeduplicationKey == TicketNotificationHelper.SlaAtRiskKey(ticket.Id, "first_response", ticket.AssignedToId!.Value)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_EnqueuesResolutionAtRiskForRunningResolutionClock()
    {
        var now = _baseTime.UtcDateTime;
        var ticket = CreateTicketWithSla(now.AddMinutes(-1300));
        ticket.Claim(Guid.NewGuid(), now.AddMinutes(-1290));
        ticket.RecordFirstResponse(now.AddMinutes(-1290));
        var publisher = new Mock<INotificationPublisher>();
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { ticket });
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(ticket.Id, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Ticket>());

        await new EvaluateSlaUseCase(_gateway.Object, _clock.Object, notificationPublisher: publisher.Object).ExecuteAsync();

        publisher.Verify(p => p.EnqueueAsync(It.Is<IReadOnlyCollection<NotificationDispatch>>(items =>
            items.Count == 1 && items.Single().EventType == "SlaAtRisk" &&
            items.Single().DeduplicationKey == TicketNotificationHelper.SlaAtRiskKey(ticket.Id, "resolution", ticket.AssignedToId!.Value)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_BatchesTeamLeadLookupsAndNotificationDispatchesPerTicketBatch()
    {
        var now = _baseTime.UtcDateTime;
        var firstTeam = Guid.NewGuid();
        var secondTeam = Guid.NewGuid();
        var firstLead = Guid.NewGuid();
        var secondLead = Guid.NewGuid();
        var first = Ticket.Create(Guid.NewGuid(), "First", "Description long enough", TicketCategories.VPN,
            now.AddMinutes(-200), initialSupportTeamId: firstTeam);
        var second = Ticket.Create(Guid.NewGuid(), "Second", "Description long enough", TicketCategories.VPN,
            now.AddMinutes(-200), initialSupportTeamId: firstTeam);
        var third = Ticket.Create(Guid.NewGuid(), "Third", "Description long enough", TicketCategories.VPN,
            now.AddMinutes(-200), initialSupportTeamId: secondTeam);
        first.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), now.AddMinutes(-200));
        second.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), now.AddMinutes(-200));
        third.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), now.AddMinutes(-200));
        first.Claim(Guid.NewGuid(), now.AddMinutes(-190));
        second.Claim(Guid.NewGuid(), now.AddMinutes(-190));
        third.Claim(Guid.NewGuid(), now.AddMinutes(-190));
        var tickets = new[] { first, second, third };
        var membership = new Mock<ISupportTeamMembershipReader>();
        membership.Setup(reader => reader.GetActiveLeadUserIdsAsync(firstTeam, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { firstLead });
        membership.Setup(reader => reader.GetActiveLeadUserIdsAsync(secondTeam, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { secondLead });
        var publisher = new Mock<INotificationPublisher>();
        IReadOnlyCollection<NotificationDispatch>? captured = null;
        publisher.Setup(p => p.EnqueueAsync(It.IsAny<IReadOnlyCollection<NotificationDispatch>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<NotificationDispatch>, CancellationToken>((items, _) => captured = items)
            .Returns(Task.CompletedTask);
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, 3, It.IsAny<CancellationToken>())).ReturnsAsync(tickets);
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(third.Id, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Ticket>());

        await new EvaluateSlaUseCase(_gateway.Object, _clock.Object, 3, membership.Object, publisher.Object).ExecuteAsync();

        membership.Verify(reader => reader.GetActiveLeadUserIdsAsync(firstTeam, It.IsAny<CancellationToken>()), Times.Once);
        membership.Verify(reader => reader.GetActiveLeadUserIdsAsync(secondTeam, It.IsAny<CancellationToken>()), Times.Once);
        publisher.Verify(p => p.EnqueueAsync(It.IsAny<IReadOnlyCollection<NotificationDispatch>>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(6, captured?.Count);
        Assert.Equal(2, captured?.Count(item => item.RecipientUserId == firstLead));
        Assert.Equal(1, captured?.Count(item => item.RecipientUserId == secondLead));
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotEnqueueSlaAtRiskForBreachedOrPausedClocks()
    {
        var now = _baseTime.UtcDateTime;
        var breached = CreateTicketWithSla(now.AddMinutes(-300));
        breached.Claim(Guid.NewGuid(), now.AddMinutes(-290));
        var paused = CreateTicketWithSla(now.AddMinutes(-1400));
        paused.Claim(Guid.NewGuid(), now.AddMinutes(-1390));
        paused.RecordFirstResponse(now.AddMinutes(-1380));
        paused.MarkPending(TicketStatus.PendingExternal, now.AddMinutes(-200));
        var tickets = new[] { breached, paused };
        var publisher = new Mock<INotificationPublisher>();
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tickets);
        _gateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(paused.Id, EvaluateSlaUseCase.DefaultBatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Ticket>());
        _gateway.Setup(g => g.UpdateBreachedMarkersAsync(breached, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await new EvaluateSlaUseCase(_gateway.Object, _clock.Object, notificationPublisher: publisher.Object).ExecuteAsync();

        publisher.Verify(p => p.EnqueueAsync(It.Is<IReadOnlyCollection<NotificationDispatch>>(
            items => items.Any(item => item.EventType == "SlaAtRisk")), It.IsAny<CancellationToken>()), Times.Never);
    }
}
