using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class CreateAdminUserUseCaseTests
{
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _departmentId = Guid.NewGuid();
    private readonly Mock<IUserAdminGateway> _accounts = new();
    private readonly Mock<IDepartmentStore> _departments = new();
    private readonly Mock<IPasswordResetQueue> _queue = new();
    private readonly Mock<IClock> _clock = new();

    private CreateAdminUserUseCase Sut(bool isAdmin = true)
    {
        var actor = Mock.Of<ICurrentUser>(user => user.IsAuthenticated && user.UserId == _adminId.ToString() && user.IsInRole(RoleNames.Admin) == isAdmin);
        _clock.SetupGet(clock => clock.UtcNow).Returns(DateTimeOffset.UtcNow);
        return new CreateAdminUserUseCase(_accounts.Object, _departments.Object, _queue.Object, actor, _clock.Object);
    }

    [Fact]
    public async Task ExecuteAsync_InvitesUserAndReportsQueueResult()
    {
        _departments.Setup(store => store.GetByIdAsync(_departmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Department.Create("IT", "IT", null, DateTime.UtcNow));
        _accounts.Setup(gateway => gateway.CreateAdminUserAsync(
                "alice@example.com", It.IsAny<string>(), "Alice", "123",
                It.Is<IReadOnlyList<string>>(roles => roles.SequenceEqual(new[] { RoleNames.Agent })), _departmentId,
                false, false, _adminId.ToString(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountCreation(new UserInfo
            {
                UserId = Guid.NewGuid().ToString(), Email = "alice@example.com", FullName = "Alice",
                Roles = [RoleNames.Agent], DepartmentId = _departmentId
            }, []));
        _queue.Setup(queue => queue.EnqueueAsync("alice@example.com", It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Sut().ExecuteAsync(new(" alice@example.com ", "Alice", "123", _departmentId, ["agent"]));

        Assert.True(result.InviteQueued);
        Assert.Equal(_departmentId, result.DepartmentId);
        _accounts.Verify(gateway => gateway.CreateAdminUserAsync("alice@example.com", It.Is<string>(password => password.Length >= 32),
            "Alice", "123", It.Is<IReadOnlyList<string>>(roles => roles.SequenceEqual(new[] { RoleNames.Agent })), _departmentId,
            false, false, _adminId.ToString(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsInviteNotQueuedWhenQueueReturnsFalse()
    {
        _accounts.Setup(gateway => gateway.CreateAdminUserAsync(
                "alice@example.com", It.IsAny<string>(), null, null, new[] { RoleNames.Requester }, null,
                false, false, _adminId.ToString(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountCreation(new UserInfo
            {
                UserId = Guid.NewGuid().ToString(), Email = "alice@example.com", Roles = [RoleNames.Requester]
            }, []));
        _queue.Setup(queue => queue.EnqueueAsync("alice@example.com", It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Sut().ExecuteAsync(new("alice@example.com", null, null, null, [RoleNames.Requester]));

        Assert.False(result.InviteQueued);
    }

    [Fact]
    public async Task ExecuteAsync_NonAdminIsForbidden()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Sut(isAdmin: false).ExecuteAsync(
            new("alice@example.com", null, null, null, [RoleNames.Requester])));
    }

    [Fact]
    public async Task ExecuteAsync_WithInitialPasswordDoesNotQueueInvite()
    {
        _accounts.Setup(gateway => gateway.CreateAdminUserAsync(
                "alice@example.com", "MyPassword123", null, null, new[] { RoleNames.Requester }, null,
                true, true, _adminId.ToString(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountCreation(new UserInfo
            {
                UserId = Guid.NewGuid().ToString(), Email = "alice@example.com", Roles = [RoleNames.Requester]
            }, []));

        var result = await Sut().ExecuteAsync(new("alice@example.com", null, null, null, [RoleNames.Requester], "MyPassword123"));

        Assert.False(result.InviteQueued);
        _queue.Verify(queue => queue.EnqueueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUnknownRoleBeforeCreatingUser()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Sut().ExecuteAsync(
            new("alice@example.com", null, null, null, ["Unknown"])));

        _accounts.Verify(gateway => gateway.CreateAdminUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_RequiresPasswordWhenInviteDisabled()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Sut().ExecuteAsync(
            new("alice@example.com", null, null, null, [RoleNames.Requester], SendInvite: false)));
    }
}
