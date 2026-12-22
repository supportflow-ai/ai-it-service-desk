using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Notifications.Domain;
using ServiceDesk.Modules.Notifications.Infrastructure;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class NotificationsP0PostgresTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    private const string Password = "Test@1234";

    private async Task<(HttpClient Client, UserInfo User)> CreateRequesterAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var user = (await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
            .CreateRequesterAsync($"notifications-p0-{Guid.NewGuid():N}@test.invalid", Password, null, default)).User!;
        var token = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>().GenerateToken(user);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, user);
    }

    [Fact]
    public async Task CompetingEmailClaimsSkipRowsHeldByAnotherTransaction()
    {
        var now = DateTime.UtcNow;
        Guid[] notificationIds;
        await using (var seedScope = factory.Services.CreateAsyncScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var recipientId = Guid.NewGuid();
            var notifications = Enumerable.Range(0, 3).Select(_ => Notification.Create(
                recipientId, "EmailClaimTest", "Claim test", "Outbox claim concurrency", now)).ToArray();
            notificationIds = notifications.Select(notification => notification.Id).ToArray();
            context.Notifications.AddRange(notifications);
            context.NotificationEmailOutbox.AddRange(notifications.Select(notification => NotificationEmailOutbox.Create(
                notification.Id, recipientId, "Claim test", "Outbox claim concurrency", now)));
            await context.SaveChangesAsync();
        }

        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var firstContext = firstScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var secondContext = secondScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var heldTransaction = await firstContext.Database.BeginTransactionAsync();
        var firstClaim = await new PostgresNotificationEmailOutboxStore(firstContext).ClaimBatchAsync(now, 1);
        var secondClaim = await new PostgresNotificationEmailOutboxStore(secondContext).ClaimBatchAsync(now, 1);

        Assert.Single(firstClaim);
        Assert.Single(secondClaim);
        Assert.NotEqual(firstClaim[0].Id, secondClaim[0].Id);
        Assert.Contains(firstClaim[0].NotificationId, notificationIds);
        Assert.Contains(secondClaim[0].NotificationId, notificationIds);
    }

    [Fact]
    public async Task NotificationDeduplicationKeyHasUniquePartialIndex()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var key = $"postgres-unique-{Guid.NewGuid():N}";
        var recipientId = Guid.NewGuid();
        context.Notifications.Add(Notification.Create(recipientId, "DedupTest", "First", "First duplicate key row",
            DateTime.UtcNow, deduplicationKey: key));
        await context.SaveChangesAsync();

        context.Notifications.Add(Notification.Create(recipientId, "DedupTest", "Second", "Second duplicate key row",
            DateTime.UtcNow, deduplicationKey: key));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        Assert.Equal(1, await context.Notifications.CountAsync(notification => notification.DeduplicationKey == key));
    }

    [Fact]
    public async Task UserCannotMarkAnotherUsersNotificationAsRead()
    {
        var owner = await CreateRequesterAsync();
        using var ownerClient = owner.Client;
        var otherUser = await CreateRequesterAsync();
        using var otherClient = otherUser.Client;
        var notification = Notification.Create(Guid.Parse(owner.User.UserId), "IsolationTest", "Private",
            "Only the recipient can mark this read.", DateTime.UtcNow);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Notifications.Add(notification);
            await context.SaveChangesAsync();
        }

        using var response = await otherClient.PostAsync($"/api/notifications/{notification.Id}/read", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await verifyContext.Notifications.AsNoTracking().Where(item => item.Id == notification.Id)
            .Select(item => item.IsRead).SingleAsync());
    }
}
