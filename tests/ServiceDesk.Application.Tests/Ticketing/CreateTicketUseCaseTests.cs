using Moq;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Modules.Ticketing.Application.Idempotency;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class CreateTicketUseCaseTests
{
    private readonly Mock<ITicketWriter> _writer = new(MockBehavior.Strict);
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly Mock<IUserDirectory> _userDirectory = new();
    private readonly Mock<ICategoryRoutingStore> _routingStore = new();
    private readonly Guid _requesterId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 11, 17, 10, 0, 0, TimeSpan.Zero);

    public CreateTicketUseCaseTests()
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_requesterId.ToString());
        _user.SetupGet(u => u.Roles).Returns([RoleNames.Requester]);
        _user.Setup(u => u.IsInRole(RoleNames.Requester)).Returns(true);
        _clock.SetupGet(c => c.UtcNow).Returns(_now);
        _userDirectory.Setup(d => d.FindDepartmentIdAsync(_requesterId, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        _routingStore.Setup(s => s.FindActiveTeamIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
    }

    [Fact]
    public async Task ExecuteAsync_InitializesSlaWithP3TargetAndStartsResolutionSegment()
    {
        Ticket? capturedTicket = null;
        CreateTicketFingerprint? capturedFingerprint = null;

        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), It.IsAny<CreateTicketFingerprint?>(), It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((t, f, _) =>
            {
                capturedTicket = t;
                capturedFingerprint = f;
            })
            .ReturnsAsync(new TicketDto(Guid.NewGuid(), "IT-2026-0001", "VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN, (int)TicketStatus.Submitted, _now.UtcDateTime));

        var useCase = new CreateTicketUseCase(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        var command = new CreateTicketCommand("VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN);

        var result = await useCase.ExecuteAsync(command);

        Assert.NotNull(result);
        Assert.NotNull(capturedTicket);
        Assert.Null(capturedFingerprint);

        // Kiểm tra SLA đã khởi tạo
        Assert.True(capturedTicket.IsSlaApplicable);
        Assert.Equal(240, capturedTicket.FirstResponseTargetMinutes); // P3: 4h = 240m
        Assert.Equal(1440, capturedTicket.ResolutionTargetMinutes); // P3: 24h = 1440m
        Assert.Null(capturedTicket.FirstRespondedAt);
        Assert.False(capturedTicket.FirstResponseBreached);
        Assert.Equal(TimeSpan.Zero, capturedTicket.ResolutionAccumulatedDuration);
        Assert.Equal(_now.UtcDateTime, capturedTicket.ResolutionSegmentStartedAt);
        Assert.Null(capturedTicket.ResolvedAt);
        Assert.False(capturedTicket.ResolutionBreached);

        _writer.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_WithIdempotencyKey_CreatesFingerprint()
    {
        CreateTicketFingerprint? capturedFingerprint = null;

        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), It.IsAny<CreateTicketFingerprint?>(), It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((_, f, _) => capturedFingerprint = f)
            .ReturnsAsync(new TicketDto(Guid.NewGuid(), "IT-2026-0001", "VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN, (int)TicketStatus.Submitted, _now.UtcDateTime));

        var useCase = new CreateTicketUseCase(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        var command = new CreateTicketCommand("VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN);

        var result = await useCase.ExecuteAsync(command, "idemp-key-123");

        Assert.NotNull(result);
        Assert.NotNull(capturedFingerprint);
        Assert.NotEmpty(capturedFingerprint.KeyHash);
        Assert.NotEmpty(capturedFingerprint.PayloadHash);
        Assert.NotEqual(0L, capturedFingerprint.LockId);

        _writer.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_SnapshotsRequesterDepartmentAndRoutesToActiveCategoryTeam()
    {
        var departmentId = Guid.NewGuid();
        var supportTeamId = Guid.NewGuid();
        Ticket? capturedTicket = null;
        _userDirectory.Setup(d => d.FindDepartmentIdAsync(_requesterId, It.IsAny<CancellationToken>())).ReturnsAsync(departmentId);
        _routingStore.Setup(s => s.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>())).ReturnsAsync(supportTeamId);
        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), null, It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((ticket, _, _) => capturedTicket = ticket)
            .ReturnsAsync((Ticket ticket, CreateTicketFingerprint? _, CancellationToken _) =>
                new TicketDto(ticket.Id, "IT-2026-0002", ticket.Title, ticket.Description, ticket.CategoryId, (int)ticket.Status, ticket.CreatedAt));

        var useCase = new CreateTicketUseCase(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        await useCase.ExecuteAsync(new("VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN));

        Assert.Equal(departmentId, capturedTicket!.RequesterDepartmentId);
        Assert.Equal(supportTeamId, capturedTicket.SupportTeamId);
        _userDirectory.VerifyAll();
        _routingStore.Verify(store => store.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>()), Times.Once);
        _writer.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutActiveRoutingRuleFallsBackToManualTriage()
    {
        Ticket? capturedTicket = null;
        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), null, It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((ticket, _, _) => capturedTicket = ticket)
            .ReturnsAsync((Ticket ticket, CreateTicketFingerprint? _, CancellationToken _) =>
                new TicketDto(ticket.Id, "IT-2026-0003", ticket.Title, ticket.Description, ticket.CategoryId, (int)ticket.Status, ticket.CreatedAt));

        var useCase = new CreateTicketUseCase(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        await useCase.ExecuteAsync(new("VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN));

        Assert.Equal(SupportTeam.ManualTriageId, capturedTicket!.SupportTeamId);
        _writer.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_WhenConfiguredTeamIsInactiveFallsBackToManualTriage()
    {
        Ticket? capturedTicket = null;
        _routingStore.Setup(store => store.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);
        _writer.Setup(writer => writer.CreateAsync(It.IsAny<Ticket>(), null, It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((ticket, _, _) => capturedTicket = ticket)
            .ReturnsAsync((Ticket ticket, CreateTicketFingerprint? _, CancellationToken _) =>
                new TicketDto(ticket.Id, "IT-2026-0004", ticket.Title, ticket.Description, ticket.CategoryId, (int)ticket.Status, ticket.CreatedAt));

        var useCase = new CreateTicketUseCase(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        await useCase.ExecuteAsync(new("VPN issue", "Cannot connect to VPN from home", TicketCategories.VPN));

        Assert.Equal(SupportTeam.ManualTriageId, capturedTicket!.SupportTeamId);
        _routingStore.Verify(store => store.FindActiveTeamIdAsync(TicketCategories.VPN, It.IsAny<CancellationToken>()), Times.Once);
        _writer.VerifyAll();
    }
}
