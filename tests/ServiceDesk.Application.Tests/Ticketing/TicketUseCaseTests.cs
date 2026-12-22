using Moq;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Idempotency;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class TicketUseCaseTests
{
    private readonly Mock<ITicketWriter> _writer = new(MockBehavior.Strict);
    private readonly Mock<ITicketQueries> _queries = new(MockBehavior.Strict);
    private readonly Mock<ISupportTeamMembershipReader> _memberships = new(MockBehavior.Strict);
    private readonly Mock<IUserDirectory> _userDirectory = new();
    private readonly Mock<ICategoryRoutingStore> _routingStore = new();
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 10, 18, 1, 0, 0, TimeSpan.Zero);
    private readonly CreateTicketUseCase _create;
    private readonly GetMyTicketsUseCase _list;
    private readonly GetTicketDetailUseCase _detail;
    private static readonly CreateTicketCommand Valid = new("  VPN issue  ", "  Cannot connect to the corporate VPN.  ", "VPN");

    public TicketUseCaseTests()
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_actor.ToString());
        _user.SetupGet(u => u.Roles).Returns([RoleNames.Requester]);
        _clock.SetupGet(c => c.UtcNow).Returns(_now);
        _userDirectory.Setup(d => d.FindDepartmentIdAsync(_actor, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        _routingStore.Setup(s => s.FindActiveTeamIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        _create = new(_writer.Object, _user.Object, _clock.Object, _userDirectory.Object, _routingStore.Object);
        _list = new(_queries.Object, _user.Object);
        _detail = new(_queries.Object, _user.Object, _memberships.Object);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sample-key")]
    public async Task Create_NormalizesDomainInputAndDelegatesOneAtomicOperation(string? key)
    {
        Ticket? captured = null;
        CreateTicketFingerprint? fingerprint = null;
        _writer.Setup(w => w.CreateAsync(It.IsAny<Ticket>(), It.IsAny<CreateTicketFingerprint?>(), It.IsAny<CancellationToken>()))
            .Callback<Ticket, CreateTicketFingerprint?, CancellationToken>((t, f, _) => { captured = t; fingerprint = f; })
            .ReturnsAsync((Ticket t, CreateTicketFingerprint? _, CancellationToken _) =>
                new TicketDto(t.Id, "IT-2026-0001", t.Title, t.Description, t.CategoryId, (int)t.Status, t.CreatedAt, t.RequesterDepartmentId));
        var result = await _create.ExecuteAsync(Valid, key);
        Assert.Equal(_actor, captured!.RequesterId);
        Assert.Equal(_now.UtcDateTime, captured.CreatedAt);
        Assert.Equal("VPN issue", result.Title);
        Assert.Equal("Cannot connect to the corporate VPN.", result.Description);
        Assert.Equal((int)TicketStatus.Submitted, result.Status);
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(key is not null, fingerprint is not null);
        if (key is not null) Assert.Equal(CreateTicketFingerprint.Create(_actor, key, Valid), fingerprint);
        _writer.VerifyAll();
        _writer.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("", "Valid description", "NET")]
    [InlineData("   ", "Valid description", "NET")]
    [InlineData("Valid", "short", "NET")]
    [InlineData("Valid", "", "NET")]
    [InlineData("Valid", "Valid description", "INVALID")]
    public async Task InvalidDomainInput_DoesNotReachPersistence(string title, string description, string category)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _create.ExecuteAsync(new(title, description, category)));
        _writer.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TitleOver100Characters_IsRejectedBeforePersistence() =>
        await Assert.ThrowsAsync<ArgumentException>(() => _create.ExecuteAsync(Valid with { Title = new string('x', 101) }));

    [Theory]
    [InlineData(0, 10)] [InlineData(1, 0)] [InlineData(1, 101)] [InlineData(int.MaxValue, 100)]
    public async Task InvalidPaging_IsRejected(int page, int pageSize)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _list.ExecuteAsync(new(page, pageSize)));
        _queries.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task List_UsesAuthenticatedActorAndPreservesPagedResult()
    {
        var result = new PagedTicketResult([], 2, 5, 12);
        _queries.Setup(q => q.GetForRequesterAsync(_actor, 2, 5, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(result);
        Assert.Same(result, await _list.ExecuteAsync(new(2, 5)));
        _queries.VerifyAll();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(int.MaxValue, 1)]
    [InlineData(21474837, 100)]
    public async Task PagingBoundary_DoesNotOverflowForValidSingleItemPages(int page, int pageSize)
    {
        var result = new PagedTicketResult([], page, pageSize, 0);
        _queries.Setup(q => q.GetForRequesterAsync(_actor, page, pageSize, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(result);
        Assert.Same(result, await _list.ExecuteAsync(new(page, pageSize)));
    }

    [Fact]
    public async Task List_TrimSearchAndPassStatusFilters()
    {
        var result = new PagedTicketResult([], 1, 10, 0);
        _queries.Setup(q => q.GetForRequesterAsync(_actor, 1, 10, "VPN", (int)TicketStatus.Submitted, It.IsAny<CancellationToken>())).ReturnsAsync(result);
        Assert.Same(result, await _list.ExecuteAsync(new(Query: " VPN ", Status: (int)TicketStatus.Submitted)));
        _queries.VerifyAll();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(999)]
    public async Task List_InvalidStatusIsRejected(int status)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _list.ExecuteAsync(new(Status: status)));
        _queries.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task List_TooLongQueryIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _list.ExecuteAsync(new(Query: new string('x', 201))));
        _queries.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(RoleNames.Requester)] [InlineData(RoleNames.Agent)] [InlineData(RoleNames.Admin)]
    public async Task Detail_UsesScopeForRole(string role)
    {
        _user.Setup(u => u.IsInRole(role)).Returns(true);
        var id = Guid.NewGuid();
        TicketReadScope scope = role switch
        {
            RoleNames.Admin => new TicketReadScope.AllTickets(),
            RoleNames.Agent => new TicketReadScope.AgentTickets(_actor, includeOwnTickets: true),
            _ => new TicketReadScope.OwnTickets(_actor)
        };
        _queries.Setup(q => q.GetByIdAsync(id, scope, It.IsAny<CancellationToken>())).ReturnsAsync((TicketDto?)null);
        Assert.Null(await _detail.ExecuteAsync(new(id)));
        _queries.VerifyAll();
    }

    [Theory]
    [InlineData("anonymous")] [InlineData("missing")] [InlineData("invalid")] [InlineData("empty")] [InlineData("no-role")]
    public async Task InvalidActor_CannotReachAnyUseCase(string mode)
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(mode != "anonymous");
        _user.SetupGet(u => u.UserId).Returns(mode switch { "missing" => null, "invalid" => "bad", "empty" => Guid.Empty.ToString(), _ => _actor.ToString() });
        if (mode == "no-role") _user.SetupGet(u => u.Roles).Returns([]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _create.ExecuteAsync(Valid));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _create.ExecuteAsync(Valid, "key"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _list.ExecuteAsync(new()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _detail.ExecuteAsync(new(Guid.NewGuid())));
        _writer.VerifyNoOtherCalls(); _queries.VerifyNoOtherCalls();
    }
}
