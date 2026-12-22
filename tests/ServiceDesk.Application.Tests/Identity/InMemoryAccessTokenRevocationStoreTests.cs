using Microsoft.Extensions.Caching.Memory;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class InMemoryAccessTokenRevocationStoreTests
{
    [Fact]
    public async Task RevokeAffectsOnlyMatchingJtiAndExpiresWithTheToken()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new InMemoryAccessTokenRevocationStore(cache);
        var now = DateTime.UtcNow;

        await store.RevokeAsync("device-one-jti", now.AddMinutes(2));
        await store.RevokeAsync("expired-jti", now.AddSeconds(-31));

        Assert.True(await store.IsRevokedAsync("device-one-jti"));
        Assert.False(await store.IsRevokedAsync("device-two-jti"));
        Assert.False(await store.IsRevokedAsync("expired-jti"));
    }

    [Fact]
    public async Task RevokeKeepsTokenDenylistedAcrossClockSkewWindow()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new InMemoryAccessTokenRevocationStore(cache);

        await store.RevokeAsync("inside-skew-jti", DateTime.UtcNow.AddSeconds(-20));
        await store.RevokeAsync("outside-skew-jti", DateTime.UtcNow.AddSeconds(-31));

        Assert.True(await store.IsRevokedAsync("inside-skew-jti"));
        Assert.False(await store.IsRevokedAsync("outside-skew-jti"));
    }
}
