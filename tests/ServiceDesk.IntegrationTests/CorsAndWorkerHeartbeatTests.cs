using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Worker;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class CorsAndWorkerHeartbeatTests
{
    [Fact]
    public void ProductionThrowsWhenAllowedOriginsMissing()
    {
        var configuration = new ConfigurationBuilder().Build();
        var environment = MockEnvironment("Production");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, environment));
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionAcceptsConfiguredOriginsFromArrayAndDelimitedString()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedOrigins:0"] = "https://app.example.invalid",
                ["AllowedOrigins"] = "https://admin.example.invalid,https://app.example.invalid"
            })
            .Build();

        var origins = ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, MockEnvironment("Production"));

        Assert.Equal(["https://app.example.invalid", "https://admin.example.invalid"], origins);
    }

    [Fact]
    public void CleanDelimitedAllowedOriginsStringIsAccepted()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedOrigins"] = "https://a.example,https://b.example"
            })
            .Build();

        var origins = ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, MockEnvironment("Production"));

        Assert.Equal(["https://a.example", "https://b.example"], origins);
    }

    [Theory]
    [InlineData("ftp://app.example")]
    [InlineData("*")]
    [InlineData("https://*.app.example")]
    [InlineData("https://user:pass@app.example")]
    [InlineData("https://app.example/path")]
    [InlineData("https://app.example/")]
    [InlineData("https://app.example?a=1")]
    [InlineData("https://app.example?")]
    [InlineData("https://app.example#frag")]
    [InlineData("https://app.example#")]
    [InlineData("not-a-url")]
    [InlineData(" https://app.example")]
    [InlineData("https://app.example ")]
    [InlineData(" https://app.example ")]
    [InlineData("https://a.example, https://b.example")]
    [InlineData("https://a.example ,https://b.example")]
    [InlineData("\thttps://app.example")]
    [InlineData("https://app.example\n")]
    [InlineData("   ")]
    public void InvalidAllowedOriginIsRejectedWithoutLeakingCredentials(string invalidOrigin)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedOrigins:0"] = invalidOrigin
            })
            .Build();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, MockEnvironment("Production")));
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("pass", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user:", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://localhost:5173", "http://localhost:5173")]
    [InlineData("https://app.example", "https://app.example")]
    [InlineData("https://app.example:8443", "https://app.example:8443")]
    [InlineData("https://app.example:443", "https://app.example")]
    [InlineData("http://app.example:80", "http://app.example")]
    [InlineData("http://127.0.0.1:3000", "http://127.0.0.1:3000")]
    public void ValidAllowedOriginsAreAcceptedAndNormalized(string configured, string expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedOrigins:0"] = configured
            })
            .Build();

        var origins = ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, MockEnvironment("Production"));

        Assert.Equal([expected], origins);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Staging")]
    public void NonProductionFallsBackToLocalhostWhenAllowedOriginsMissing(string environmentName)
    {
        var configuration = new ConfigurationBuilder().Build();

        var origins = ServiceDesk.Api.Program.ResolveAllowedOrigins(configuration, MockEnvironment(environmentName));

        Assert.Equal(["http://localhost:5173"], origins);
    }

    [Fact]
    public void WriteHeartbeatCreatesDirectoryAndWritesAtomically()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-test-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "worker-heartbeat");
        var stamp = new DateTimeOffset(2026, 12, 31, 5, 0, 0, TimeSpan.Zero);

        try
        {
            WorkerHeartbeatService.WriteHeartbeat(path, stamp);

            Assert.True(File.Exists(path));
            Assert.Equal(stamp.ToString("O"), File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task HeartbeatServiceWritesImmediatelyAndStopsGracefully()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-svc-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "worker-heartbeat");
        var stamp = new DateTimeOffset(2026, 12, 31, 5, 1, 0, TimeSpan.Zero);
        var clock = new Mock<IClock>();
        clock.SetupGet(c => c.UtcNow).Returns(stamp);

        try
        {
            using var service = new WorkerHeartbeatService(
                Options.Create(new WorkerHeartbeatOptions
                {
                    HeartbeatPath = path,
                    HeartbeatIntervalSeconds = 1
                }),
                NullLogger<WorkerHeartbeatService>.Instance,
                clock.Object);

            await service.StartAsync(CancellationToken.None);
            Assert.True(File.Exists(path));
            Assert.Equal(stamp.ToString("O"), File.ReadAllText(path));
            await service.StopAsync(CancellationToken.None);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static IHostEnvironment MockEnvironment(string environmentName)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.EnvironmentName).Returns(environmentName);
        return environment.Object;
    }
}
