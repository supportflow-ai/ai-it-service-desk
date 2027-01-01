using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class UpdateUserDepartmentUseCaseTests
{
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _departmentId = Guid.NewGuid();
    private readonly Mock<IUserProfileGateway> _profiles = new();
    private readonly Mock<IDepartmentStore> _departments = new();
    private readonly Mock<IClock> _clock = new();

    private UpdateUserDepartmentUseCase Sut(bool isAdmin = true)
    {
        var actor = Mock.Of<ICurrentUser>(user => user.IsAuthenticated && user.UserId == _adminId.ToString() && user.IsInRole(RoleNames.Admin) == isAdmin);
        _clock.SetupGet(clock => clock.UtcNow).Returns(new DateTimeOffset(2026, 12, 22, 5, 0, 0, TimeSpan.Zero));
        return new UpdateUserDepartmentUseCase(_profiles.Object, _departments.Object, actor, _clock.Object);
    }

    [Fact]
    public async Task ExecuteAsync_UpdatesDepartmentForExistingUser()
    {
        _departments.Setup(store => store.GetByIdAsync(_departmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Department.Create("IT", "IT", null, DateTime.UtcNow));
        _profiles.Setup(gateway => gateway.UpdateDepartmentAsync(_userId.ToString(), _departmentId,
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await Sut().ExecuteAsync(_userId, new UpdateUserDepartmentRequest(_departmentId));

        _profiles.Verify(gateway => gateway.UpdateDepartmentAsync(_userId.ToString(), _departmentId,
            new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUnknownDepartment()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Sut().ExecuteAsync(_userId, new UpdateUserDepartmentRequest(_departmentId)));

        _profiles.Verify(gateway => gateway.UpdateDepartmentAsync(It.IsAny<string>(), It.IsAny<Guid?>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownUserThrowsNotFound()
    {
        _profiles.Setup(gateway => gateway.UpdateDepartmentAsync(_userId.ToString(), null,
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Sut().ExecuteAsync(_userId, new UpdateUserDepartmentRequest(null)));
    }

    [Fact]
    public async Task ExecuteAsync_NonAdminIsForbidden()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Sut(isAdmin: false).ExecuteAsync(
            _userId, new UpdateUserDepartmentRequest(null)));
    }
}
