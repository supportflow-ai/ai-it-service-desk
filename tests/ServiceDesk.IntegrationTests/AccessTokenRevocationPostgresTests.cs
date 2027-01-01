using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class AccessTokenRevocationPostgresTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    [Fact]
    public async Task RevocationIsSharedAcrossScopesAndHonorsAccessTokenClockSkew()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new MutableClock(now);
        var jti = $"shared-{Guid.NewGuid():N}";
        await using (var revokeScope = factory.Services.CreateAsyncScope())
        {
            var context = revokeScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await new PostgresAccessTokenRevocationStore(context, clock).RevokeAsync(jti, now.UtcDateTime.AddSeconds(-10));
        }

        await using (var validationScope = factory.Services.CreateAsyncScope())
        {
            var context = validationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var store = new PostgresAccessTokenRevocationStore(context, clock);
            Assert.True(await store.IsRevokedAsync(jti));

            clock.UtcNowValue = now.AddSeconds(21);
            Assert.False(await store.IsRevokedAsync(jti));
        }
    }

    [Fact]
    public async Task PurgeExpiredDeletesExpiredRowsInBatches()
    {
        var now = DateTime.UtcNow;
        var jti = $"purge-{Guid.NewGuid():N}";
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.RevokedAccessTokens.Add(RevokedAccessToken.Create(jti, now.AddSeconds(-1), now.AddMinutes(-1)));
        await context.SaveChangesAsync();

        var store = new PostgresAccessTokenRevocationStore(context, new MutableClock(new DateTimeOffset(now)));
        Assert.Equal(1, await store.PurgeExpiredAsync(now, 1));
        Assert.False(await context.RevokedAccessTokens.AnyAsync(token => token.Jti == jti));
    }

    private sealed class MutableClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNowValue { get; set; } = utcNow;
        public DateTimeOffset UtcNow => UtcNowValue;
    }
}
