using FluentAssertions;
using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.UnlockUser;
using ServiceDesk.Modules.Identity.Application.UpdateUserStatus;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public class UserStatusAndUnlockTests
{
    [Fact]
    public async Task UpdateUserStatus_SelfDeactivate_ReturnsFailure()
    {
        var adminId = Guid.NewGuid();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == adminId.ToString() && u.IsInRole(RoleNames.Admin));
        var clock = Mock.Of<IClock>(c => c.UtcNow == DateTimeOffset.UtcNow);
        var sut = new UpdateUserStatusUseCase(Mock.Of<IUserAccountGateway>(), user, clock);

        var result = await sut.ExecuteAsync(adminId, new(false, "Tự khóa"));

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainSingle();
    }

    [Fact]
    public async Task UpdateUserStatus_NonAdmin_ThrowsUnauthorized()
    {
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Agent));
        var clock = Mock.Of<IClock>(c => c.UtcNow == DateTimeOffset.UtcNow);
        var sut = new UpdateUserStatusUseCase(Mock.Of<IUserAccountGateway>(), user, clock);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.ExecuteAsync(Guid.NewGuid(), new(false)));
    }

    [Fact]
    public async Task UnlockUser_AdminRole_CallsGateway()
    {
        var targetId = Guid.NewGuid();
        var actorId = Guid.NewGuid().ToString();
        var user = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Admin));
        var gateway = new Mock<IUserAccountGateway>();
        gateway.Setup(g => g.UnlockUserAsync(targetId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityOperationResult.Success());

        var sut = new UnlockUserUseCase(gateway.Object, user);
        var result = await sut.ExecuteAsync(targetId);

        result.Succeeded.Should().BeTrue();
        gateway.Verify(g => g.UnlockUserAsync(targetId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
