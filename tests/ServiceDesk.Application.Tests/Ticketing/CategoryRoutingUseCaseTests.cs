using Moq;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.SupportTeams;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class CategoryRoutingUseCaseTests
{
    private readonly Mock<ICategoryRoutingStore> _routingStore = new(MockBehavior.Strict);
    private readonly Mock<ISupportTeamStore> _teamStore = new(MockBehavior.Strict);
    private readonly Mock<ICurrentUser> _currentUser = new();
    private readonly Mock<IClock> _clock = new();

    public CategoryRoutingUseCaseTests()
    {
        _currentUser.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(true);
        _currentUser.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _clock.SetupGet(clock => clock.UtcNow).Returns(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task GetRules_AsAgentReturnsConfiguredRules()
    {
        var rules = new[] { new CategoryRoutingRuleDto(TicketCategories.VPN, Guid.NewGuid(), "Network", "NET", true, DateTime.UtcNow) };
        _routingStore.Setup(store => store.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(rules);

        var useCase = new GetCategoryRoutingRulesUseCase(_routingStore.Object, _currentUser.Object);

        Assert.Same(rules, await useCase.ExecuteAsync());
        _routingStore.VerifyAll();
    }

    [Fact]
    public async Task Upsert_ValidRuleReturnsDtoWithoutReReadingStore()
    {
        var team = SupportTeam.Create("NET", "Network");
        var expected = new CategoryRoutingRuleDto(TicketCategories.VPN, team.Id, team.Name, team.Code, true, _clock.Object.UtcNow.UtcDateTime);
        _teamStore.Setup(store => store.GetTeamByIdAsync(team.Id, It.IsAny<CancellationToken>())).ReturnsAsync(team);
        _routingStore.Setup(store => store.UpsertAsync(TicketCategories.VPN, team.Id, true, expected.UpdatedAt, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var useCase = new UpsertCategoryRoutingRuleUseCase(_routingStore.Object, _teamStore.Object, _currentUser.Object, _clock.Object);
        var result = await useCase.ExecuteAsync(TicketCategories.VPN, new(team.Id));

        Assert.Equal(expected, result);
        _routingStore.VerifyAll();
        _routingStore.Verify(store => store.GetByCategoryIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _teamStore.VerifyAll();
    }

    [Fact]
    public async Task Upsert_InvalidCategoryDoesNotReachStores()
    {
        var useCase = new UpsertCategoryRoutingRuleUseCase(_routingStore.Object, _teamStore.Object, _currentUser.Object, _clock.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync("UNKNOWN", new(Guid.NewGuid())));

        _routingStore.VerifyNoOtherCalls();
        _teamStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Upsert_InactiveTeamIsRejected()
    {
        var team = SupportTeam.Create("NET", "Network");
        team.Update("Network", false);
        _teamStore.Setup(store => store.GetTeamByIdAsync(team.Id, It.IsAny<CancellationToken>())).ReturnsAsync(team);
        var useCase = new UpsertCategoryRoutingRuleUseCase(_routingStore.Object, _teamStore.Object, _currentUser.Object, _clock.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(TicketCategories.VPN, new(team.Id)));

        _routingStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Delete_AsAdminRemovesRule()
    {
        _routingStore.Setup(store => store.DeleteAsync(TicketCategories.VPN, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var useCase = new DeleteCategoryRoutingRuleUseCase(_routingStore.Object, _currentUser.Object);

        await useCase.ExecuteAsync(TicketCategories.VPN);

        _routingStore.VerifyAll();
    }
}
