using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class UpdateCurrentUserProfileUseCaseTests
{
    private readonly Mock<IUserProfileGateway> _accounts = new();
    private readonly Mock<ICurrentUser> _currentUser = new();
    private readonly Guid _userId = Guid.NewGuid();

    public UpdateCurrentUserProfileUseCaseTests()
    {
        _currentUser.SetupGet(u => u.IsAuthenticated).Returns(true);
        _currentUser.SetupGet(u => u.UserId).Returns(_userId.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ValidInputs_UpdatesAndReturnsProfile()
    {
        var expectedUser = new UserInfo
        {
            UserId = _userId.ToString(),
            Email = "test@example.com",
            FullName = "Nguyễn Văn A",
            PhoneNumber = "0912345678",
            Roles = ["Requester"]
        };

        _accounts.Setup(a => a.UpdateProfileAsync(_userId.ToString(), "Nguyễn Văn A", "0912345678", null, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedUser);

        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);
        var result = await useCase.ExecuteAsync(new UpdateCurrentUserProfileCommand("Nguyễn Văn A", "0912345678"));

        Assert.NotNull(result);
        Assert.Equal("0912345678", result.PhoneNumber);
        Assert.Equal("Nguyễn Văn A", result.FullName);
    }

    [Fact]
    public async Task ExecuteAsync_PhoneTooLong_ThrowsArgumentException()
    {
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);
        var command = new UpdateCurrentUserProfileCommand("Name", new string('1', 25));

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(command));
    }

    [Fact]
    public async Task ExecuteAsync_NameTooLong_ThrowsArgumentException()
    {
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);
        var command = new UpdateCurrentUserProfileCommand(new string('A', 101), "0912345678");

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(command));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("file:///tmp/avatar.png")]
    [InlineData("not a url")]
    [InlineData("https://example.test/avatar.png\r\nInjected: value")]
    [InlineData("https://example.test/avatar with space.png")]
    [InlineData("https://user:pass@example.test/avatar.png")]
    public async Task ExecuteAsync_RejectsUnsafeAvatarUrl(string avatarUrl)
    {
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new(null, null, avatarUrl)));
        _accounts.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAvatarUrlLongerThanFiveHundredCharacters()
    {
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new(null, null, "https://example.test/" + new string('a', 500))));
        _accounts.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_ValidAvatarUrlIsForwarded()
    {
        const string avatarUrl = "https://images.example.test/avatar.png";
        _accounts.Setup(accounts => accounts.UpdateProfileAsync(_userId.ToString("D"), null, null, avatarUrl, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserInfo { UserId = _userId.ToString("D"), Email = "person@example.test", AvatarUrl = avatarUrl });
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        var result = await useCase.ExecuteAsync(new(null, null, avatarUrl));

        Assert.Equal(avatarUrl, result!.AvatarUrl);
        _accounts.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_ClearAvatarIsForwarded()
    {
        _accounts.Setup(accounts => accounts.UpdateProfileAsync(_userId.ToString("D"), null, null, null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserInfo { UserId = _userId.ToString("D"), Email = "person@example.test" });
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        var result = await useCase.ExecuteAsync(new(null, null, ClearAvatar: true));

        Assert.Null(result!.AvatarUrl);
        _accounts.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_CannotSetAndClearAvatarTogether()
    {
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new(null, null,
            "https://images.example.test/avatar.png", ClearAvatar: true)));

        _accounts.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_StoresCanonicalAbsoluteAvatarUrl()
    {
        const string input = "https://IMAGES.EXAMPLE.TEST/avatar.png";
        const string normalized = "https://images.example.test/avatar.png";
        _accounts.Setup(accounts => accounts.UpdateProfileAsync(_userId.ToString("D"), null, null, normalized, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserInfo { UserId = _userId.ToString("D"), Email = "person@example.test", AvatarUrl = normalized });
        var useCase = new UpdateCurrentUserProfileUseCase(_accounts.Object, _currentUser.Object);

        await useCase.ExecuteAsync(new(null, null, input));

        _accounts.VerifyAll();
    }
}
