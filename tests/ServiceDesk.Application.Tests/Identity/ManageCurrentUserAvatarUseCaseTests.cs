using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class ManageCurrentUserAvatarUseCaseTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Mock<ICurrentUser> _currentUser = new();
    private readonly Mock<IUserProfileGateway> _profiles = new();
    private readonly Mock<IObjectStorageService> _storage = new();

    public ManageCurrentUserAvatarUseCaseTests()
    {
        _currentUser.SetupGet(user => user.IsAuthenticated).Returns(true);
        _currentUser.SetupGet(user => user.UserId).Returns(_userId.ToString("D"));
        _storage.SetupGet(storage => storage.DefaultBucket).Returns("avatars-test");
        _storage.SetupGet(storage => storage.UploadExpirySeconds).Returns(900);
        _storage.SetupGet(storage => storage.DownloadExpirySeconds).Returns(300);
    }

    [Fact]
    public async Task CreateUploadUrlUsesPerUserPendingPrefixAndRequiredHeaders()
    {
        var upload = new PresignedUpload("https://storage/upload", DateTime.UtcNow.AddMinutes(15),
            RequiredHeaders: new Dictionary<string, string> { ["Content-Type"] = "image/png" });
        _storage.Setup(storage => storage.CreateUploadAsync("avatars-test", It.IsAny<string>(), "image/png", 1024,
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(upload);

        var result = await UseCase().CreateUploadUrlAsync(new("profile.png", "image/png", 1024));

        Assert.StartsWith($"uploads/pending/avatars/{_userId:D}/", result.StorageKey);
        Assert.EndsWith(".png", result.StorageKey);
        Assert.Equal("https://storage/upload", result.UploadUrl);
        Assert.Equal("image/png", result.RequiredHeaders["Content-Type"]);
    }

    [Theory]
    [InlineData("application/pdf", 10)]
    [InlineData("image/jpeg", 0)]
    [InlineData("image/webp", 2097153)]
    public async Task UploadUrlRejectsUnsupportedContentOrSize(string contentType, long size)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().CreateUploadUrlAsync(new("avatar.png", contentType, size)));
        _storage.Verify(storage => storage.CreateUploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmCopiesVerifiedPendingObjectAndSetsAvatar()
    {
        var pending = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}.webp";
        var user = new UserInfo { UserId = _userId.ToString("D"), Email = "person@example.test", AvatarUrl = "https://storage/avatar" };
        SetupVerifiedObject(pending, 1024, "image/webp", WebpBytes(1024));
        _profiles.Setup(profiles => profiles.SetAvatarAsync(_userId.ToString("D"), null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await UseCase().ConfirmAsync(new(pending, "image/webp", 1024));

        Assert.Equal(user, result);
        _storage.Verify(storage => storage.CopyAsync("avatars-test", pending,
            It.Is<string>(key => key.StartsWith($"avatars/{_userId:D}/", StringComparison.Ordinal) && key.EndsWith(".webp", StringComparison.Ordinal)),
            "etag-1", It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(storage => storage.DeleteAsync("avatars-test", pending, It.IsAny<CancellationToken>()), Times.Once);
        _profiles.VerifyAll();
    }

    [Fact]
    public async Task ConfirmDeletesMismatchedPendingObjectAndRejectsIt()
    {
        var pending = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}.png";
        _storage.Setup(storage => storage.StatAsync("avatars-test", pending, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredObject(2048, "image/png", "etag-1"));

        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().ConfirmAsync(new(pending, "image/png", 1024)));

        _storage.Verify(storage => storage.DeleteAsync("avatars-test", pending, It.IsAny<CancellationToken>()), Times.Once);
        _profiles.Verify(profiles => profiles.SetAvatarAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmRejectsPendingKeyOwnedByAnotherUser()
    {
        var otherUserId = Guid.NewGuid();
        var key = $"uploads/pending/avatars/{otherUserId:D}/{Guid.NewGuid():N}.webp";

        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().ConfirmAsync(new(key, "image/webp", 16)));

        _storage.Verify(storage => storage.StatAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmRejectsStorageKeyContainingTraversal()
    {
        var key = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}..webp";

        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().ConfirmAsync(new(key, "image/webp", 16)));

        _storage.Verify(storage => storage.StatAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmDeletesPendingObjectWhenStoredContentTypeDoesNotMatch()
    {
        var pending = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}.webp";
        _storage.Setup(storage => storage.StatAsync("avatars-test", pending, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredObject(16, "image/png", "etag-1"));

        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().ConfirmAsync(new(pending, "image/webp", 16)));

        _storage.Verify(storage => storage.DeleteAsync("avatars-test", pending, It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(storage => storage.CopyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmDeletesPendingObjectWhenMagicBytesDoNotMatch()
    {
        var pending = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}.webp";
        SetupVerifiedObject(pending, 16, "image/webp", new byte[16]);

        await Assert.ThrowsAsync<ArgumentException>(() => UseCase().ConfirmAsync(new(pending, "image/webp", 16)));

        _storage.Verify(storage => storage.DeleteAsync("avatars-test", pending, It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(storage => storage.CopyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmDeletesCopiedFinalObjectWhenProfileSaveFails()
    {
        var pending = $"uploads/pending/avatars/{_userId:D}/{Guid.NewGuid():N}.webp";
        SetupVerifiedObject(pending, 16, "image/webp", WebpBytes(16));
        _profiles.Setup(profiles => profiles.SetAvatarAsync(_userId.ToString("D"), null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("profile save failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => UseCase().ConfirmAsync(new(pending, "image/webp", 16)));

        _storage.Verify(storage => storage.DeleteAsync("avatars-test",
            It.Is<string>(key => key.StartsWith($"avatars/{_userId:D}/", StringComparison.Ordinal)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateUploadUrlNormalizesContentTypeBeforeSigning()
    {
        _storage.Setup(storage => storage.CreateUploadAsync("avatars-test", It.IsAny<string>(), "image/webp", 16,
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PresignedUpload("https://storage/upload", DateTime.UtcNow.AddMinutes(15)));

        await UseCase().CreateUploadUrlAsync(new("avatar.webp", " IMAGE/WEBP ", 16));

        _storage.Verify(storage => storage.CreateUploadAsync("avatars-test", It.IsAny<string>(), "image/webp", 16,
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteClearsCurrentUsersAvatar()
    {
        var cleared = new UserInfo { UserId = _userId.ToString("D"), Email = "person@example.test" };
        _profiles.Setup(profiles => profiles.SetAvatarAsync(_userId.ToString("D"), null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cleared);

        Assert.Equal(cleared, await UseCase().DeleteAsync());
        _profiles.VerifyAll();
    }

    private ManageCurrentUserAvatarUseCase UseCase() => new(_profiles.Object, _currentUser.Object, _storage.Object);

    private void SetupVerifiedObject(string key, int size, string contentType, byte[] bytes)
    {
        _storage.Setup(storage => storage.StatAsync("avatars-test", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredObject(size, contentType, "etag-1"));
        _storage.Setup(storage => storage.ReadPrefixAsync("avatars-test", key, "etag-1", 16, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bytes.Take(16).ToArray());
    }

    private static byte[] WebpBytes(int size)
    {
        var bytes = new byte[size];
        bytes[0] = (byte)'R'; bytes[1] = (byte)'I'; bytes[2] = (byte)'F'; bytes[3] = (byte)'F';
        bytes[8] = (byte)'W'; bytes[9] = (byte)'E'; bytes[10] = (byte)'B'; bytes[11] = (byte)'P';
        return bytes;
    }
}
