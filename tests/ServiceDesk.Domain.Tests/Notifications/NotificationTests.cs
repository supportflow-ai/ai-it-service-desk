using FluentAssertions;
using ServiceDesk.Modules.Notifications.Domain;
using Xunit;

namespace ServiceDesk.Domain.Tests.Notifications;

public sealed class NotificationTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 4, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_WithValidInput_SetsUnreadStateAndNormalizesText()
    {
        var recipientId = Guid.NewGuid();
        var entityId = Guid.NewGuid();

        var notification = Notification.Create(
            recipientId,
            "  TicketCreated  ",
            "  Đã tiếp nhận yêu cầu  ",
            "  Nội dung thông báo  ",
            Now,
            "  Ticket  ",
            entityId,
            "  ticket:1:created:u1  ");

        notification.Id.Should().NotBeEmpty();
        notification.RecipientUserId.Should().Be(recipientId);
        notification.EventType.Should().Be("TicketCreated");
        notification.Title.Should().Be("Đã tiếp nhận yêu cầu");
        notification.Body.Should().Be("Nội dung thông báo");
        notification.EntityType.Should().Be("Ticket");
        notification.EntityId.Should().Be(entityId);
        notification.DeduplicationKey.Should().Be("ticket:1:created:u1");
        notification.IsRead.Should().BeFalse();
        notification.ReadAt.Should().BeNull();
        notification.CreatedAt.Should().Be(Now);
    }

    [Fact]
    public void Create_WithInvalidArguments_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => Notification.Create(Guid.Empty, "E", "T", "B", Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(Guid.NewGuid(), " ", "T", "B", Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(Guid.NewGuid(), "E", " ", "B", Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(Guid.NewGuid(), "E", "T", " ", Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(
            Guid.NewGuid(), "E", new string('a', Notification.MaxTitleLength + 1), "B", Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(
            Guid.NewGuid(), "E", "T", new string('a', Notification.MaxBodyLength + 1), Now));
        Assert.Throws<ArgumentException>(() => Notification.Create(
            Guid.NewGuid(), "E", "T", "B", Now, deduplicationKey: new string('k', Notification.MaxDeduplicationKeyLength + 1)));
    }

    [Fact]
    public void MarkRead_IsIdempotentAndPreservesFirstReadAt()
    {
        var notification = Notification.Create(Guid.NewGuid(), "TicketCreated", "Title", "Body", Now);
        var firstRead = Now.AddMinutes(5);
        var secondRead = Now.AddMinutes(10);

        notification.MarkRead(firstRead).Should().BeTrue();
        notification.IsRead.Should().BeTrue();
        notification.ReadAt.Should().Be(firstRead);

        notification.MarkRead(secondRead).Should().BeFalse();
        notification.ReadAt.Should().Be(firstRead);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 60)]
    [InlineData(8, 60)]
    public void Outbox_ComputeBackoff_FollowsExponentialCap(int attempts, int expectedSeconds)
    {
        NotificationEmailOutbox.ComputeBackoff(attempts).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public void Outbox_ReplacesHeaderLineBreaksInSubject()
    {
        var outbox = NotificationEmailOutbox.Create(Guid.NewGuid(), Guid.NewGuid(), "Subject\r\nInjected: yes", "Body", Now);

        outbox.Subject.Should().Be("Subject  Injected: yes");
    }

    [Fact]
    public void Outbox_RecordFailure_RetriesUntilMaxAttemptsThenFailsPermanently()
    {
        var outbox = NotificationEmailOutbox.Create(Guid.NewGuid(), Guid.NewGuid(), "Subject", "Body", Now);

        for (var i = 1; i < NotificationEmailOutbox.MaxAttempts; i++)
        {
            outbox.MarkClaimed(Guid.NewGuid(), Now);
            outbox.RecordFailure(Now, isPermanentError: false, "TransientDeliveryFailure");
            outbox.FailedPermanentlyAt.Should().BeNull();
            outbox.LeaseId.Should().BeNull();
            outbox.NextAttemptAt.Should().Be(Now.Add(NotificationEmailOutbox.ComputeBackoff(i)));
        }

        outbox.MarkClaimed(Guid.NewGuid(), Now);
        outbox.RecordFailure(Now, isPermanentError: false, "TransientDeliveryFailure");
        outbox.FailedPermanentlyAt.Should().Be(Now);
        outbox.FailureCode.Should().Be("TransientDeliveryFailure");
    }

    [Fact]
    public void Outbox_RecordFailure_PermanentErrorStopsImmediately()
    {
        var outbox = NotificationEmailOutbox.Create(Guid.NewGuid(), Guid.NewGuid(), "Subject", "Body", Now);
        outbox.MarkClaimed(Guid.NewGuid(), Now);

        outbox.RecordFailure(Now, isPermanentError: true, "RecipientEmailMissing");

        outbox.FailedPermanentlyAt.Should().Be(Now);
        outbox.FailureCode.Should().Be("RecipientEmailMissing");
        outbox.LeaseId.Should().BeNull();
    }

    [Fact]
    public void Outbox_MarkSent_ClearsLeaseAndFailureCode()
    {
        var outbox = NotificationEmailOutbox.Create(Guid.NewGuid(), Guid.NewGuid(), "Subject", "Body", Now);
        outbox.MarkClaimed(Guid.NewGuid(), Now);
        outbox.RecordFailure(Now, isPermanentError: false, "TransientDeliveryFailure");
        outbox.MarkClaimed(Guid.NewGuid(), Now.AddSeconds(10));

        var sentAt = Now.AddSeconds(12);
        outbox.MarkSent(sentAt);

        outbox.SentAt.Should().Be(sentAt);
        outbox.LeaseId.Should().BeNull();
        outbox.LeaseUntil.Should().BeNull();
        outbox.FailureCode.Should().BeNull();
    }
}
