using FluentAssertions;
using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class ListAdminUsersUseCaseTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  alice@example.com  ", "alice@example.com")]
    [InlineData("Nguyễn_Văn%", "Nguyễn_Văn%")]
    public async Task ExecuteAsync_NormalizesQueryAndReturnsExtendedRows(string? inputQuery, string? expectedQuery)
    {
        var adminId = Guid.NewGuid().ToString();
        var actor = Mock.Of<ICurrentUser>(u =>
            u.IsAuthenticated && u.UserId == adminId && u.IsInRole(RoleNames.Admin));
        var expected = new AdminUserPage(
            [new AdminUserRow("u-1", "Nguyễn Văn A", [RoleNames.Agent], "v1", "alice@example.com", true, false)],
            1,
            20,
            1);
        var gateway = new Mock<IUserAdminGateway>();
        gateway.Setup(g => g.ListAdminUsersAsync(1, 20, null, It.IsAny<CancellationToken>(), expectedQuery))
            .ReturnsAsync(expected);

        var sut = new ListAdminUsersUseCase(gateway.Object, actor);
        var page = await sut.ExecuteAsync(1, 20, null, CancellationToken.None, inputQuery);

        page.Should().BeSameAs(expected);
        page.Items.Single().Email.Should().Be("alice@example.com");
        page.Items.Single().IsActive.Should().BeTrue();
        page.Items.Single().IsLockedOut.Should().BeFalse();
        gateway.Verify(g => g.ListAdminUsersAsync(1, 20, null, It.IsAny<CancellationToken>(), expectedQuery), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_NonAdmin_ThrowsUnauthorized()
    {
        var actorId = Guid.NewGuid().ToString();
        var actor = Mock.Of<ICurrentUser>(u =>
            u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Agent));
        var sut = new ListAdminUsersUseCase(Mock.Of<IUserAdminGateway>(), actor);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            sut.ExecuteAsync(1, 20, null, CancellationToken.None, "alice"));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsQueryLongerThan200Characters()
    {
        var adminId = Guid.NewGuid().ToString();
        var actor = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == adminId && u.IsInRole(RoleNames.Admin));
        var gateway = new Mock<IUserAdminGateway>(MockBehavior.Strict);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ListAdminUsersUseCase(gateway.Object, actor).ExecuteAsync(1, 20, null, CancellationToken.None, new string('x', 201)));

        gateway.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_ForwardsDepartmentFilter()
    {
        var adminId = Guid.NewGuid().ToString();
        var actor = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == adminId && u.IsInRole(RoleNames.Admin));
        var departmentId = Guid.NewGuid();
        var gateway = new Mock<IUserAdminGateway>();
        gateway.Setup(g => g.ListAdminUsersAsync(1, 20, null, It.IsAny<CancellationToken>(), null, departmentId))
            .ReturnsAsync(new AdminUserPage([], 1, 20, 0));

        await new ListAdminUsersUseCase(gateway.Object, actor)
            .ExecuteAsync(1, 20, null, CancellationToken.None, departmentId: departmentId);

        gateway.Verify(g => g.ListAdminUsersAsync(1, 20, null, It.IsAny<CancellationToken>(), null, departmentId), Times.Once);
    }
}
