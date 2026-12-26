using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.Modules.Notifications.Infrastructure;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class NotificationPublisherDedupRacePostgresTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    [Fact]
    public async Task DuplicateDedupConflictInsideOuterTransactionIsAbsorbedBySavepoint()
    {
        var deduplicationKey = $"savepoint-{Guid.NewGuid():N}";
        var competingRecipient = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var connectionString = context.Database.GetConnectionString()!;
        var interceptor = new InsertCompetingNotificationInterceptor(connectionString, deduplicationKey, competingRecipient);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(interceptor)
            .Options;
        await using var publisherContext = new ApplicationDbContext(options);
        await using var transaction = await publisherContext.Database.BeginTransactionAsync();
        var publisher = new PostgresNotificationPublisher(publisherContext, new FixedClock(DateTimeOffset.UtcNow),
            NullLogger<PostgresNotificationPublisher>.Instance);

        await publisher.EnqueueAsync([new NotificationDispatch("RaceTest", Guid.NewGuid(), "Contested", "Duplicate within outer transaction.",
            DeduplicationKey: deduplicationKey)]);
        await publisherContext.Database.ExecuteSqlRawAsync("SELECT 1");
        await transaction.CommitAsync();

        await using var verify = factory.Services.CreateAsyncScope();
        var verificationContext = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await verificationContext.Notifications.CountAsync(n => n.DeduplicationKey == deduplicationKey));
    }

    [Fact]
    public async Task ConcurrentDedupConflictDoesNotDiscardOtherNotificationOrEmail()
    {
        var deduplicationKey = $"race-{Guid.NewGuid():N}";
        var competingRecipient = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var connectionString = context.Database.GetConnectionString()!;
        var interceptor = new InsertCompetingNotificationInterceptor(connectionString, deduplicationKey, competingRecipient);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(interceptor)
            .Options;
        await using var publisherContext = new ApplicationDbContext(options);
        var publisher = new PostgresNotificationPublisher(publisherContext, new FixedClock(DateTimeOffset.UtcNow),
            NullLogger<PostgresNotificationPublisher>.Instance);
        var otherRecipient = Guid.NewGuid();
        await publisher.EnqueueAsync([
            new NotificationDispatch("RaceTest", Guid.NewGuid(), "Contested", "This key is inserted by the competing writer.",
                DeduplicationKey: deduplicationKey, EmailSubject: "Contested subject", EmailBody: "Contested email."),
            new NotificationDispatch("RaceTest", otherRecipient, "Valid", "This item is unrelated to the contested key.",
                DeduplicationKey: $"other-{Guid.NewGuid():N}", EmailSubject: "Valid subject", EmailBody: "Valid email.")
        ]);

        Assert.Equal(1, await context.Notifications.CountAsync(notification => notification.DeduplicationKey == deduplicationKey));
        var savedOther = await context.Notifications.SingleAsync(notification => notification.RecipientUserId == otherRecipient && notification.Title == "Valid");
        Assert.True(await context.NotificationEmailOutbox.AnyAsync(outbox => outbox.NotificationId == savedOther.Id && outbox.Subject == "Valid subject"));
        Assert.False(await context.NotificationEmailOutbox.AnyAsync(outbox => outbox.NotificationId == savedOther.Id && outbox.Subject == "Contested subject"));
    }

    private sealed class InsertCompetingNotificationInterceptor(string connectionString, string key, Guid recipientId) : SaveChangesInterceptor
    {
        private int _inserted;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _inserted, 1) == 0)
            {
                var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options;
                await using var competingContext = new ApplicationDbContext(options);
                competingContext.Notifications.Add(Notification.Create(recipientId, "RaceTest", "Competitor", "Winning competing insert.",
                    DateTime.UtcNow, deduplicationKey: key));
                await competingContext.SaveChangesAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}
