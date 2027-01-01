using FluentAssertions;
using Moq;
using ServiceDesk.Modules.Ticketing.Application.Assignment;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Conversation;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Modules.Ticketing.Application.Idempotency;
using ServiceDesk.Modules.Ticketing.Application.Lifecycle;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Sla;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class TicketNotificationTriggerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 5, 0, 0, TimeSpan.Zero);

    private readonly Mock<ITicketWriter> _writer = new();
    private readonly Mock<ITicketTimelineStore> _timeline = new();
    private readonly Mock<IAgentDirectory> _agentDirectory = new();
    private readonly Mock<IUserDirectory> _userDirectory = new();
    private readonly Mock<ICategoryRoutingStore> _routingStore = new();
    private readonly Mock<ISupportTeamStore> _teamStore = new();
    private readonly Mock<ISupportTeamMembershipReader> _memberships = new();
    private readonly Mock<ISlaEvaluationGateway> _slaGateway = new();
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly List<NotificationDispatch> _published = [];
    private readonly Mock<INotificationPublisher> _publisher = new();

    public TicketNotificationTriggerTests()
    {
        _clock.SetupGet(c => c.UtcNow).Returns(Now);
        _timeline.Setup(s => s.ExecuteScopedAsync(_writer.Object, It.IsAny<Guid>(), It.IsAny<TicketReadScope>(),
                It.IsAny<Func<Ticket, Task<TimelineItemDto>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (ITicketWriter writer, Guid id, TicketReadScope scope, Func<Ticket, Task<TimelineItemDto>> write, CancellationToken ct) =>
                await write(await writer.GetForUpdateAsync(id, scope, ct) ?? throw new KeyNotFoundException("Ticket not found.")));
        _publisher.Setup(p => p.EnqueueAsync(It.IsAny<IReadOnlyCollection<NotificationDispatch>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<NotificationDispatch>, CancellationToken>((items, _) => _published.AddRange(items))
            .Returns(Task.CompletedTask);
    }

    private void SetUser(Guid id, params string[] roles)
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(id.ToString());
        _user.SetupGet(u => u.Roles).Returns(roles);
        _user.Setup(u => u.IsInRole(It.IsAny<string>())).Returns<string>(role => roles.Contains(role, StringComparer.Ordinal));
    }

    private static TicketDto ToDto(Ticket t, uint revision = 2) =>
        new(t.Id, t.TicketNumber ?? "IT-2026-0001", t.Title, t.Description, t.CategoryId, (int)t.Status, t.CreatedAt,
            t.RequesterDepartmentId, t.RequesterId, t.AssignedToId, t.AssignedAt, t.UpdatedAt, revision,
            t.Priority?.ToString(), t.Impact?.ToString(), t.Urgency?.ToString(), null, t.SupportTeamId);

    [Fact]
    public async Task CreateTicket_NewTicket_NotifiesRequesterAndActiveTeamMembersExceptRequester()
    {
        var requesterId = Guid.NewGuid();
        var member1 = Guid.NewGuid();
        var member2 = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        SetUser(requesterId, RoleNames.Requester);

        _userDirectory.Setup(d => d.FindDepartmentIdAsync(requesterId, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        _routingStore.Setup(r => r.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>())).ReturnsAsync(teamId);
        _memberships.Setup(m => m.GetActiveMemberUserIdsAsync(teamId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([requesterId, member1, member2]);
        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), It.IsAny<CreateTicketFingerprint?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Ticket t, CreateTicketFingerprint? _, CancellationToken _) => ToDto(t, 1));

        var useCase = new CreateTicketUseCase(
            _writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object, _memberships.Object, _publisher.Object);
        var created = await useCase.ExecuteAsync(new("Lỗi VPN", "Không thể kết nối VPN nội bộ từ sáng", TicketCategories.VPN));

        _published.Should().HaveCount(3);
        _published.Select(n => n.RecipientUserId).Should().BeEquivalentTo([requesterId, member1, member2]);
        _published.Should().AllSatisfy(n =>
        {
            n.EventType.Should().Be("TicketCreated");
            n.DeduplicationKey.Should().Be($"ticket:{created.Id}:created:{n.RecipientUserId}");
            n.EmailSubject.Should().NotBeNullOrWhiteSpace();
        });
    }

    [Fact]
    public async Task CreateTicket_IdempotencyReplay_DoesNotPublishNotification()
    {
        var requesterId = Guid.NewGuid();
        var replayedId = Guid.NewGuid();
        SetUser(requesterId, RoleNames.Requester);

        _userDirectory.Setup(d => d.FindDepartmentIdAsync(requesterId, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        _routingStore.Setup(r => r.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), It.IsAny<CreateTicketFingerprint?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketDto(replayedId, "IT-2026-0099", "Old", "Old description 12345", TicketCategories.VPN,
                (int)TicketStatus.Submitted, Now.UtcDateTime, RequesterId: requesterId, SupportTeamId: SupportTeam.ManualTriageId, Revision: 1));

        var useCase = new CreateTicketUseCase(
            _writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object, _memberships.Object, _publisher.Object);
        await useCase.ExecuteAsync(new("Lỗi VPN", "Không thể kết nối VPN nội bộ từ sáng", TicketCategories.VPN), "idem-key-1");

        _published.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignTicket_OtherAgent_NotifiesAssignee_SelfAssign_DoesNot()
    {
        var actorId = Guid.NewGuid();
        var assigneeId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        SetUser(actorId, RoleNames.Admin);

        var ticket = Ticket.Create(Guid.NewGuid(), "Lỗi máy in", "Máy in tầng 2 không nhận lệnh in", TicketCategories.HW, Now.UtcDateTime, initialSupportTeamId: teamId);
        _writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        _writer.Setup(w => w.GetRevision(ticket)).Returns(1u);
        _writer.Setup(w => w.UpdateTicketWithAuditAsync(ticket, It.IsAny<TicketComment>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ToDto(ticket, 2));
        _agentDirectory.Setup(a => a.IsAgentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var useCase = new AssignTicketUseCase(_writer.Object, _agentDirectory.Object, _memberships.Object, _user.Object, _clock.Object, _publisher.Object);
        await useCase.ExecuteAsync(new(ticket.Id, assigneeId, 1));

        _published.Should().ContainSingle(n =>
            n.EventType == "TicketAssigned" &&
            n.RecipientUserId == assigneeId &&
            n.DeduplicationKey == $"ticket:{ticket.Id}:assign:2:{assigneeId}");

        _published.Clear();
        await useCase.ExecuteAsync(new(ticket.Id, actorId, 1));
        _published.Should().BeEmpty();
    }

    [Fact]
    public async Task TransferTicket_NotifiesActiveTargetMembersAndRequesterExcludingActor()
    {
        var actorId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var targetTeamId = Guid.NewGuid();
        var targetMember = Guid.NewGuid();
        SetUser(actorId, RoleNames.Admin);

        var ticket = Ticket.Create(requesterId, "Lỗi mạng", "Mất kết nối mạng LAN phòng họp", TicketCategories.NET, Now.UtcDateTime);
        var targetTeam = SupportTeam.Create("NETWORK", "Network Team");
        _writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        _writer.Setup(w => w.GetRevision(ticket)).Returns(1u);
        _writer.Setup(w => w.UpdateTicketWithAuditAsync(ticket, It.IsAny<TicketComment>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ToDto(ticket, 3));
        _teamStore.Setup(s => s.GetTeamByIdAsync(targetTeamId, It.IsAny<CancellationToken>())).ReturnsAsync(new SupportTeamSnapshot(targetTeam, 1));
        _memberships.Setup(m => m.GetActiveMemberUserIdsAsync(targetTeamId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([actorId, targetMember]);

        var useCase = new TransferTicketUseCase(_writer.Object, _teamStore.Object, _memberships.Object, _user.Object, _clock.Object, _publisher.Object);
        await useCase.ExecuteAsync(new(ticket.Id, new TransferTicketRequest(targetTeamId, "Chuyển đội mạng xử lý", 1)));

        _published.Select(n => n.RecipientUserId).Should().BeEquivalentTo([targetMember, requesterId]);
        _published.Should().AllSatisfy(n =>
        {
            n.EventType.Should().Be("TicketTransferred");
            n.DeduplicationKey.Should().Be($"ticket:{ticket.Id}:transfer:3:{n.RecipientUserId}");
        });
    }

    [Fact]
    public async Task AddComment_StaffPublicComment_NotifiesRequester_AndSkipsDuplicate()
    {
        var staffId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        SetUser(staffId, RoleNames.Agent);

        var ticket = Ticket.Create(requesterId, "Lỗi email", "Không nhận được email bên ngoài", TicketCategories.MAIL, Now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        _agentDirectory.Setup(d => d.GetDisplayNameAsync(staffId, It.IsAny<CancellationToken>())).ReturnsAsync("Agent A");
        var commentId = Guid.NewGuid();
        var savedItem = new TimelineItemDto(commentId, ticket.Id, staffId, "Agent A", RoleNames.Agent, "Đang kiểm tra", false, Now.UtcDateTime);
        _timeline.Setup(t => t.FindRecentDuplicateAsync(ticket.Id, staffId, It.IsAny<string>(), false, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TimelineItemDto?)null);
        _timeline.Setup(t => t.AddToOpenTicketAsync(It.IsAny<TicketComment>(), It.IsAny<CancellationToken>())).ReturnsAsync(savedItem);

        var useCase = new AddCommentUseCase(_writer.Object, _timeline.Object, _agentDirectory.Object, _user.Object, _clock.Object, _memberships.Object, _publisher.Object);
        await useCase.ExecuteAsync(new(ticket.Id, "Đang kiểm tra"));

        _published.Should().ContainSingle(n =>
            n.EventType == "TicketCommentAdded" &&
            n.RecipientUserId == requesterId &&
            n.DeduplicationKey == $"ticket:{ticket.Id}:comment:{commentId}:{requesterId}");

        _published.Clear();
        _timeline.Setup(t => t.FindRecentDuplicateAsync(ticket.Id, staffId, It.IsAny<string>(), false, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(savedItem);
        await useCase.ExecuteAsync(new(ticket.Id, "Đang kiểm tra"));
        _published.Should().BeEmpty();
    }

    [Fact]
    public async Task AddComment_RequesterComment_NotifiesAssigneeOrTeamMembers()
    {
        var requesterId = Guid.NewGuid();
        var assigneeId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        SetUser(requesterId, RoleNames.Requester);

        var ticket = Ticket.Create(requesterId, "Lỗi VPN", "Không truy cập được tài nguyên", TicketCategories.VPN, Now.UtcDateTime, initialSupportTeamId: teamId);
        ticket.Claim(assigneeId, Now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        _agentDirectory.Setup(d => d.GetDisplayNameAsync(requesterId, It.IsAny<CancellationToken>())).ReturnsAsync("Requester");
        var commentId = Guid.NewGuid();
        _timeline.Setup(t => t.FindRecentDuplicateAsync(ticket.Id, requesterId, It.IsAny<string>(), false, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TimelineItemDto?)null);
        _timeline.Setup(t => t.AddToOpenTicketAsync(It.IsAny<TicketComment>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TimelineItemDto(commentId, ticket.Id, requesterId, "Requester", RoleNames.Requester, "Đã thử lại", false, Now.UtcDateTime));

        var useCase = new AddCommentUseCase(_writer.Object, _timeline.Object, _agentDirectory.Object, _user.Object, _clock.Object, _memberships.Object, _publisher.Object);
        await useCase.ExecuteAsync(new(ticket.Id, "Đã thử lại"));

        _published.Should().ContainSingle(n => n.RecipientUserId == assigneeId && n.EventType == "TicketCommentAdded");
    }

    [Fact]
    public async Task ResolveAndPendingUser_NotifyRequester_PendingExternalAndSelfActionDoNot()
    {
        var agentId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        SetUser(agentId, RoleNames.Agent);

        var ticket = Ticket.Create(requesterId, "Lỗi phần mềm", "Ứng dụng báo lỗi khi mở file", TicketCategories.SW, Now.UtcDateTime);
        ticket.Claim(agentId, Now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        _writer.Setup(w => w.GetRevision(ticket)).Returns(1u);
        _writer.Setup(w => w.UpdateTicketWithAuditAsync(ticket, It.IsAny<TicketComment>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ToDto(ticket, 4));

        var pendingUseCase = new PendingTicketUseCase(_writer.Object, _memberships.Object, _user.Object, _clock.Object, _publisher.Object);
        await pendingUseCase.ExecuteAsync(new(ticket.Id, TicketStatus.PendingExternal, 1));
        _published.Should().BeEmpty();

        ticket.ResumeFromPending(Now.UtcDateTime);
        await pendingUseCase.ExecuteAsync(new(ticket.Id, TicketStatus.PendingUser, 1));
        _published.Should().ContainSingle(n =>
            n.EventType == "TicketPendingUser" &&
            n.RecipientUserId == requesterId &&
            n.DeduplicationKey == $"ticket:{ticket.Id}:status:{(int)TicketStatus.PendingUser}:4:{requesterId}");

        _published.Clear();
        ticket.ResumeFromPending(Now.UtcDateTime);
        var resolveUseCase = new ResolveTicketUseCase(_writer.Object, _memberships.Object, _user.Object, _clock.Object, _publisher.Object);
        await resolveUseCase.ExecuteAsync(new(ticket.Id, "Đã cài lại", 1));
        _published.Should().ContainSingle(n =>
            n.EventType == "TicketResolved" &&
            n.RecipientUserId == requesterId &&
            n.DeduplicationKey == $"ticket:{ticket.Id}:status:{(int)TicketStatus.Resolved}:4:{requesterId}");
    }

    [Fact]
    public async Task EvaluateSla_OnConfirmedBreach_NotifiesAssigneeAndTeamLeads_SkipsConflict_AndResilientToPublisherError()
    {
        var assigneeId = Guid.NewGuid();
        var leadId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var createdAt = Now.UtcDateTime.AddHours(-30);

        var tUpdated = Ticket.Create(Guid.NewGuid(), "Ticket breach", "Ticket description long enough", TicketCategories.VPN, createdAt, initialSupportTeamId: teamId);
        tUpdated.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), createdAt);
        tUpdated.Assign(assigneeId, createdAt.AddMinutes(5));

        var tConflict = Ticket.Create(Guid.NewGuid(), "Ticket conflict", "Ticket description long enough", TicketCategories.VPN, createdAt, initialSupportTeamId: teamId);
        tConflict.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), createdAt);
        tConflict.Assign(assigneeId, createdAt.AddMinutes(5));

        _slaGateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync([tUpdated, tConflict]);
        _slaGateway.Setup(g => g.UpdateBreachedMarkersAsync(tUpdated, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _slaGateway.Setup(g => g.UpdateBreachedMarkersAsync(tConflict, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _memberships.Setup(m => m.GetActiveLeadUserIdsAsync(teamId, It.IsAny<CancellationToken>())).ReturnsAsync([leadId]);

        var useCase = new EvaluateSlaUseCase(_slaGateway.Object, _clock.Object, 100, _memberships.Object, _publisher.Object);
        var result = await useCase.ExecuteAsync();

        result.UpdatedCount.Should().Be(1);
        result.ConflictCount.Should().Be(1);
        _published.Should().HaveCount(4); // 2 clocks x 2 recipients (assignee + lead)
        _published.Select(n => n.DeduplicationKey).Should().BeEquivalentTo([
            TicketNotificationHelper.SlaBreachedKey(tUpdated.Id, "first_response", assigneeId),
            TicketNotificationHelper.SlaBreachedKey(tUpdated.Id, "first_response", leadId),
            TicketNotificationHelper.SlaBreachedKey(tUpdated.Id, "resolution", assigneeId),
            TicketNotificationHelper.SlaBreachedKey(tUpdated.Id, "resolution", leadId)
        ]);

        // AtRisk hook key format check
        var atRiskItems = TicketNotificationHelper.BuildSlaAtRisk(tUpdated, "resolution", [assigneeId]);
        atRiskItems.Should().ContainSingle(n =>
            n.EventType == "SlaAtRisk" &&
            n.DeduplicationKey == TicketNotificationHelper.SlaAtRiskKey(tUpdated.Id, "resolution", assigneeId));

        // Publisher failure must not fail SLA evaluation
        var tResilient = Ticket.Create(Guid.NewGuid(), "Ticket resilient", "Ticket description long enough", TicketCategories.VPN, createdAt, initialSupportTeamId: teamId);
        tResilient.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), createdAt);
        tResilient.Assign(assigneeId, createdAt.AddMinutes(5));
        _slaGateway.Setup(g => g.GetActiveSlaTicketsBatchAsync(null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync([tResilient]);
        _slaGateway.Setup(g => g.UpdateBreachedMarkersAsync(tResilient, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _publisher.Setup(p => p.EnqueueAsync(It.IsAny<IReadOnlyCollection<NotificationDispatch>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("notification DB down"));

        var resilientResult = await useCase.ExecuteAsync();
        resilientResult.UpdatedCount.Should().Be(1);
        resilientResult.FailedCount.Should().Be(0);
    }
}
