using Moq;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.GetTicketDetail;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class TicketAllowedActionsTests
{
    private readonly Mock<ITicketQueries> _queries = new(MockBehavior.Strict);
    private readonly Mock<ISupportTeamMembershipReader> _memberships = new(MockBehavior.Strict);
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _teamId = Guid.NewGuid();
    private readonly GetTicketDetailUseCase _detail;

    public TicketAllowedActionsTests()
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_actor.ToString());
        _user.SetupGet(u => u.Roles).Returns([RoleNames.Agent]);
        _user.Setup(u => u.IsInRole(It.IsAny<string>())).Returns(false);
        _detail = new(_queries.Object, _user.Object, _memberships.Object);
    }

    private TicketDto MakeTicket(TicketStatus status, Guid? requesterId = null, Guid? assignedToId = null, Guid? teamId = null) =>
        new(
            Guid.NewGuid(),
            "IT-2026-0001",
            "Lỗi mạng nội bộ",
            "Không thể truy cập tài nguyên nội bộ qua VPN.",
            "NET",
            (int)status,
            new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc),
            RequesterId: requesterId ?? _other,
            AssignedToId: assignedToId,
            Revision: 3,
            SupportTeamId: teamId ?? _teamId);

    private void SetupRole(params string[] roles)
    {
        _user.SetupGet(u => u.Roles).Returns(roles);
        _user.Setup(u => u.IsInRole(It.IsAny<string>())).Returns<string>(r => roles.Contains(r, StringComparer.Ordinal));
    }

    [Fact]
    public async Task RequesterOwner_OnSubmittedAndResolved_ReceivesOwnerActionsWithoutTeamLookup()
    {
        SetupRole(RoleNames.Requester);
        var submitted = MakeTicket(TicketStatus.Submitted, requesterId: _actor);
        _queries.Setup(q => q.GetByIdAsync(submitted.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(submitted);

        var detailSubmitted = await _detail.ExecuteAsync(new(submitted.Id));
        Assert.NotNull(detailSubmitted?.AllowedActions);
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: false, Pend: false, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: true, Reopen: false, Close: false, Cancel: true), detailSubmitted!.AllowedActions);

        var resolved = MakeTicket(TicketStatus.Resolved, requesterId: _actor);
        _queries.Setup(q => q.GetByIdAsync(resolved.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(resolved);

        var detailResolved = await _detail.ExecuteAsync(new(resolved.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: false, Pend: false, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: false, Reopen: true, Close: true, Cancel: false), detailResolved!.AllowedActions);

        _memberships.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AssignedNonLeadAgent_OnInProgress_CanResolveAndPend_CannotAssignOrTransfer()
    {
        SetupRole(RoleNames.Agent);
        var ticket = MakeTicket(TicketStatus.InProgress, assignedToId: _actor);
        _queries.Setup(q => q.GetByIdAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _detail.ExecuteAsync(new(ticket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: true, Pend: true, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: false, Reopen: false, Close: false, Cancel: false), result!.AllowedActions);
    }

    [Fact]
    public async Task AssignedNonLeadAgent_OnPendingExternal_CanResolveAndResume()
    {
        SetupRole(RoleNames.Agent);
        var ticket = MakeTicket(TicketStatus.PendingExternal, assignedToId: _actor);
        _queries.Setup(q => q.GetByIdAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _detail.ExecuteAsync(new(ticket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: true, Pend: false, Resume: true,
            Assign: false, Unassign: false, Transfer: false,
            Update: false, Reopen: false, Close: false, Cancel: false), result!.AllowedActions);
    }

    [Fact]
    public async Task OtherNonLeadAgentInTeam_OnInProgressAssignedToSomeoneElse_CannotResolvePendOrManageTeam()
    {
        SetupRole(RoleNames.Agent);
        var ticket = MakeTicket(TicketStatus.InProgress, assignedToId: _other);
        _queries.Setup(q => q.GetByIdAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _detail.ExecuteAsync(new(ticket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: false, Pend: false, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: false, Reopen: false, Close: false, Cancel: false), result!.AllowedActions);
    }

    [Fact]
    public async Task TeamLead_OnInProgressAssignedToSomeoneElse_CanResolvePendAssignAndTransfer()
    {
        SetupRole(RoleNames.Agent);
        var ticket = MakeTicket(TicketStatus.InProgress, assignedToId: _other);
        _queries.Setup(q => q.GetByIdAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _detail.ExecuteAsync(new(ticket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: true, Pend: true, Resume: false,
            Assign: true, Unassign: false, Transfer: true,
            Update: false, Reopen: false, Close: false, Cancel: false), result!.AllowedActions);
    }

    [Fact]
    public async Task TeamLead_OnAssignedToSomeoneElse_CanAssignUnassignTransfer_CannotClaim()
    {
        SetupRole(RoleNames.Agent);
        var ticket = MakeTicket(TicketStatus.Assigned, assignedToId: _other);
        _queries.Setup(q => q.GetByIdAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _detail.ExecuteAsync(new(ticket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: false, Pend: false, Resume: false,
            Assign: true, Unassign: true, Transfer: true,
            Update: false, Reopen: false, Close: false, Cancel: false), result!.AllowedActions);
    }

    [Fact]
    public async Task Admin_OnAssignedAndClosed_EvaluatesWithoutTeamLeadLookup()
    {
        SetupRole(RoleNames.Admin);
        var assigned = MakeTicket(TicketStatus.Assigned, assignedToId: _other);
        _queries.Setup(q => q.GetByIdAsync(assigned.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(assigned);

        var detailAssigned = await _detail.ExecuteAsync(new(assigned.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: true, Resolve: false, Pend: false, Resume: false,
            Assign: true, Unassign: true, Transfer: true,
            Update: false, Reopen: false, Close: false, Cancel: false), detailAssigned!.AllowedActions);

        var closed = MakeTicket(TicketStatus.Closed, assignedToId: _other);
        _queries.Setup(q => q.GetByIdAsync(closed.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(closed);

        var detailClosed = await _detail.ExecuteAsync(new(closed.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: false, Resolve: false, Pend: false, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: false, Reopen: false, Close: false, Cancel: false), detailClosed!.AllowedActions);

        _memberships.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentViewingOwnSubmittedTicket_ClaimMatchesTeamMembership(bool isTeamMember)
    {
        SetupRole(RoleNames.Agent);
        var ownTicket = MakeTicket(TicketStatus.Submitted, requesterId: _actor);
        _queries.Setup(q => q.GetByIdAsync(ownTicket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownTicket);
        _memberships.Setup(m => m.IsLeadAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _memberships.Setup(m => m.IsMemberAsync(_teamId, _actor, It.IsAny<CancellationToken>())).ReturnsAsync(isTeamMember);

        var detail = await _detail.ExecuteAsync(new(ownTicket.Id));
        Assert.Equal(new TicketAllowedActionsDto(
            Claim: isTeamMember, Resolve: false, Pend: false, Resume: false,
            Assign: false, Unassign: false, Transfer: false,
            Update: true, Reopen: false, Close: false, Cancel: true), detail!.AllowedActions);
    }
}
