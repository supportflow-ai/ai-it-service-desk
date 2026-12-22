using System.Net.Mail;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using ServiceDesk.Modules.Notifications.Application.Contracts;
using ServiceDesk.Modules.Notifications.Application.Email;
using ServiceDesk.Modules.Notifications.Application.Ports;
using ServiceDesk.Modules.Notifications.Application.Reading;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.Modules.Notifications.Infrastructure;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Notifications;

public sealed class NotificationUseCasesTests
{
    private readonly Mock<INotificationStore> _store = new();
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 22, 4, 30, 0, TimeSpan.Zero);

    public NotificationUseCasesTests()
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_userId.ToString());
        _user.SetupGet(u => u.Roles).Returns([RoleNames.Requester]);
        _clock.SetupGet(c => c.UtcNow).Returns(_now);
    }

    [Fact]
    public async Task GetNotifications_Unauthenticated_ThrowsUnauthorized()
    {
        _user.SetupGet(u => u.IsAuthenticated).Returns(false);
        var useCase = new GetNotificationsUseCase(_store.Object, _user.Object);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => useCase.ExecuteAsync());
    }

    [Fact]
    public void EmailWorkerBatchFitsWithinLease()
    {
        Assert.True(NotificationEmailWorker.BatchSize * NotificationEmailProcessor.SendTimeoutSeconds < NotificationEmailOutbox.LeaseSeconds);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task GetNotifications_InvalidPagination_ThrowsArgumentException(int page, int pageSize)
    {
        var useCase = new GetNotificationsUseCase(_store.Object, _user.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(false, page, pageSize));
    }

    [Fact]
    public async Task GetNotifications_OffsetOverflow_ThrowsBeforeStoreCall()
    {
        var useCase = new GetNotificationsUseCase(_store.Object, _user.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(false, int.MaxValue, 100));

        _store.Verify(s => s.GetPagedAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetNotifications_ScopesStrictlyToAuthenticatedUser()
    {
        var expected = new PagedNotificationsResult([], 2, 10, 0, 3);
        _store.Setup(s => s.GetPagedAsync(_userId, true, 2, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await new GetNotificationsUseCase(_store.Object, _user.Object).ExecuteAsync(true, 2, 10);

        result.Should().BeSameAs(expected);
    }

    [Fact]
    public async Task GetUnreadCount_ReturnsCountForAuthenticatedUser()
    {
        _store.Setup(s => s.GetUnreadCountAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(7);

        var result = await new GetUnreadNotificationCountUseCase(_store.Object, _user.Object).ExecuteAsync();

        result.Count.Should().Be(7);
    }

    [Fact]
    public async Task MarkRead_MissingOrForeignNotification_ThrowsKeyNotFound()
    {
        var notificationId = Guid.NewGuid();
        _store.Setup(s => s.MarkReadAsync(_userId, notificationId, _now.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var useCase = new MarkNotificationReadUseCase(_store.Object, _user.Object, _clock.Object);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => useCase.ExecuteAsync(notificationId));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => useCase.ExecuteAsync(Guid.Empty));
    }

    [Fact]
    public async Task MarkRead_OwnedNotification_ReturnsReadResponse()
    {
        var notificationId = Guid.NewGuid();
        _store.Setup(s => s.MarkReadAsync(_userId, notificationId, _now.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await new MarkNotificationReadUseCase(_store.Object, _user.Object, _clock.Object)
            .ExecuteAsync(notificationId);

        result.Should().Be(new MarkNotificationReadResponse(notificationId, true));
    }

    [Fact]
    public async Task MarkAllRead_UpdatesCurrentUserOnly()
    {
        _store.Setup(s => s.MarkAllReadAsync(_userId, _now.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(4);

        var result = await new MarkAllNotificationsReadUseCase(_store.Object, _user.Object, _clock.Object)
            .ExecuteAsync();

        result.UpdatedCount.Should().Be(4);
    }

    [Fact]
    public async Task EmailProcessor_MissingRecipientEmail_FailsPermanentlyWithoutSending()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var logger = new RecordingLogger<NotificationEmailProcessor>();

        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object, logger);
        await processor.ProcessItemAsync(item);

        sender.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        outboxStore.Verify(s => s.MarkFailedAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, true, "RecipientEmailMissing", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmailProcessor_Success_MarksSent()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var logger = new RecordingLogger<NotificationEmailProcessor>();

        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("user@example.com");

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object, logger);
        await processor.ProcessItemAsync(item);

        sender.Verify(s => s.SendAsync("user@example.com", item.Subject, item.Body, It.IsAny<CancellationToken>()), Times.Once);
        outboxStore.Verify(s => s.MarkSentAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmailProcessor_TransientSmtpError_SchedulesRetryWithoutLoggingEmailPii()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var logger = new RecordingLogger<NotificationEmailProcessor>();

        const string secretEmail = "sensitive.person@example.com";
        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(secretEmail);
        sender.Setup(s => s.SendAsync(secretEmail, item.Subject, item.Body, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SmtpException(SmtpStatusCode.ServiceNotAvailable, $"Temp fail for {secretEmail}"));

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object, logger);
        await processor.ProcessItemAsync(item);

        outboxStore.Verify(s => s.MarkFailedAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, false, "TransientDeliveryFailure", It.IsAny<CancellationToken>()), Times.Once);
        logger.Messages.Should().NotBeEmpty();
        logger.Messages.Should().AllSatisfy(msg => msg.Should().NotContain(secretEmail));
    }

    [Fact]
    public async Task EmailProcessor_PermanentSmtp5xxError_FailsPermanently()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var logger = new RecordingLogger<NotificationEmailProcessor>();

        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("bounce@example.com");
        sender.Setup(s => s.SendAsync("bounce@example.com", item.Subject, item.Body, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SmtpException(SmtpStatusCode.MailboxUnavailable, "User unknown"));

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object, logger);
        await processor.ProcessItemAsync(item);

        outboxStore.Verify(s => s.MarkFailedAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, true, "PermanentDeliveryFailure", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmailProcessor_FormatException_FailsPermanently()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var logger = new RecordingLogger<NotificationEmailProcessor>();

        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("not-an-email");
        sender.Setup(s => s.SendAsync("not-an-email", item.Subject, item.Body, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FormatException("Invalid email"));

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object, logger);
        await processor.ProcessItemAsync(item);

        outboxStore.Verify(s => s.MarkFailedAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, true, "PermanentDeliveryFailure", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmailProcessor_ArgumentException_FailsPermanently()
    {
        var outboxStore = new Mock<INotificationEmailOutboxStore>();
        var userDirectory = new Mock<IUserDirectory>();
        var sender = new Mock<INotificationEmailSender>();
        var item = ClaimedOutbox();
        userDirectory.Setup(d => d.FindEmailAsync(item.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("recipient@example.com");
        sender.Setup(s => s.SendAsync("recipient@example.com", item.Subject, item.Body, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("Invalid subject"));

        var processor = new NotificationEmailProcessor(outboxStore.Object, userDirectory.Object, sender.Object, _clock.Object,
            new RecordingLogger<NotificationEmailProcessor>());
        await processor.ProcessItemAsync(item);

        outboxStore.Verify(s => s.MarkFailedAsync(item.Id, item.LeaseId!.Value, _now.UtcDateTime, true,
            "PermanentDeliveryFailure", It.IsAny<CancellationToken>()), Times.Once);
    }

    private NotificationEmailOutbox ClaimedOutbox()
    {
        var item = NotificationEmailOutbox.Create(Guid.NewGuid(), Guid.NewGuid(), "Tiêu đề", "Nội dung", _now.UtcDateTime);
        item.MarkClaimed(Guid.NewGuid(), _now.UtcDateTime);
        return item;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
