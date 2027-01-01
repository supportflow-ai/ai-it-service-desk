using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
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

        var validator = new ServiceDesk.Api.Program.CorsOriginsValidator(configuration, environment);
        var validation = validator.Validate(null, new Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions());
        Assert.True(validation.Failed);
        Assert.Contains("AllowedOrigins", validation.FailureMessage, StringComparison.Ordinal);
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

        var origins = ParseOrigins(configuration, "Production");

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

        var origins = ParseOrigins(configuration, "Production");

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
    [InlineData("https://app.example\\")]
    [InlineData("https://a..example")]
    [InlineData("https://app.example,")]
    [InlineData(",https://app.example")]
    [InlineData(";;")]
    [InlineData("http://app.example")]
    [InlineData("https://app.example#")]
    [InlineData("https://app.example.")]
    [InlineData("https://a.example,,https://b.example")]
    [InlineData("https://a.example,,b")]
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

        Assert.False(ServiceDesk.Api.Program.TryParseAllowedOrigins(configuration, MockEnvironment("Production"), out _, out var error));
        Assert.Contains("AllowedOrigins", error, StringComparison.Ordinal);
        Assert.DoesNotContain("pass", error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user:", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://localhost:5173", "http://localhost:5173")]
    [InlineData("https://app.example", "https://app.example")]
    [InlineData("https://app.example:8443", "https://app.example:8443")]
    [InlineData("https://app.example:443", "https://app.example")]
    [InlineData("http://app.example:80", "http://app.example")]
    [InlineData("http://127.0.0.1:3000", "http://127.0.0.1:3000")]
    [InlineData("https://APP.EXAMPLE", "https://app.example")]
    [InlineData("https://[::1]:8443", "https://[::1]:8443")]
    public void ValidAllowedOriginsAreAcceptedAndNormalized(string configured, string expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedOrigins:0"] = configured
            })
            .Build();

        var environmentName = configured.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "Staging" : "Production";
        var origins = ParseOrigins(configuration, environmentName);

        Assert.Equal([expected], origins);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void NonProductionAllowsMissingAllowedOriginsForConfiguredFallback(string environmentName)
    {
        var configuration = new ConfigurationBuilder().Build();

        var origins = ParseOrigins(configuration, environmentName);

        Assert.Empty(origins);
    }

    [Fact]
    public void UnicodeAndPunycodeHostsAreDeduplicated()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AllowedOrigins:0"] = "https://bücher.example",
            ["AllowedOrigins:1"] = "https://xn--bcher-kva.example"
        }).Build();
        Assert.Equal(["https://xn--bcher-kva.example"], ParseOrigins(config, "Production"));
    }

    [Theory]
    [InlineData("scalar", "")]
    [InlineData("array", "")]
    public void EmptyScalarOrSingleEmptyArrayElementIsUnconfigured(string shape, string value)
    {
        var key = shape == "scalar" ? "AllowedOrigins" : "AllowedOrigins:0";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        Assert.Empty(ParseOrigins(config, "Development"));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(60, true)]
    [InlineData(-1, false)]
    [InlineData(61, false)]
    public void HeartbeatIntervalMustBeBetweenOneAndSixtySeconds(int seconds, bool valid)
    {
        var options = new WorkerHeartbeatOptions
        {
            HeartbeatIntervalSeconds = seconds,
            HeartbeatPath = Path.Combine(Path.GetTempPath(), "worker-heartbeat-test")
        };
        Assert.Equal(valid, WorkerHeartbeatOptions.IsValid(options));
    }

    [Fact]
    public void AddWorkerServicesValidatesHeartbeatOptionsOnStart()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:HeartbeatIntervalSeconds"] = "61",
            ["Otp:Key"] = OtpTestSettings.Key,
            ["Email:Smtp:Host"] = "smtp.test.invalid",
            ["Email:Smtp:FromAddress"] = "no-reply@test.invalid",
            ["Database:ConnectionString"] = "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test"
        }).Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(item => item.EnvironmentName).Returns("Testing");
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddSingleton(environment.Object);
        services.AddWorkerServices(config);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains("HeartbeatIntervalSeconds", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("relative/heartbeat")]
    [InlineData("/tmp/../heartbeat")]
    [InlineData("/tmp/heartbeat\0bad")]
    public void InvalidHeartbeatPathIsRejected(string path)
    {
        Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = path }));
    }

    [Fact]
    public void HeartbeatPathAllowsNullAndEmptyButRejectsWhitespaceAndTrailingWhitespaceOrSeparator()
    {
        var defaultPath = Path.Combine(Path.GetTempPath(), "worker-heartbeat");
        foreach (var path in new string?[] { null, "" })
        {
            var options = new WorkerHeartbeatOptions { HeartbeatPath = path };
            Assert.True(WorkerHeartbeatOptions.IsValid(options));
            Assert.Equal(defaultPath, WorkerHeartbeatService.ResolvePath(path));
        }
        Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = "   " }));
        var absolutePath = Path.Combine(Path.GetTempPath(), "worker-heartbeat");
        Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = absolutePath + " " }));
        Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = absolutePath + Path.DirectorySeparatorChar }));
    }

    [Fact]
    public void HeartbeatPathTrimsTrailingSeparatorAndRejectsLeafSymlink()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-link-{Guid.NewGuid():N}");
        var target = Path.Combine(dir, "target");
        var link = Path.Combine(dir, "heartbeat-link");
        Directory.CreateDirectory(target);
        try
        {
            var defaultPath = Path.Combine(Path.GetTempPath(), "worker-heartbeat");
            Assert.Equal(defaultPath, WorkerHeartbeatService.ResolvePath(null));
            Assert.Equal(defaultPath, WorkerHeartbeatService.ResolvePath(""));
            Assert.Equal(target, WorkerHeartbeatService.ResolvePath(target + Path.DirectorySeparatorChar));
            try { Directory.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (OperatingSystem.IsWindows()) return;
                throw;
            }
            Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = link + Path.DirectorySeparatorChar }));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HeartbeatPathRejectsParentDirectorySymlink()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-parent-link-{Guid.NewGuid():N}");
        var target = Path.Combine(dir, "target");
        var link = Path.Combine(dir, "link");
        Directory.CreateDirectory(target);
        try
        {
            try { Directory.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (OperatingSystem.IsWindows()) return;
                throw;
            }
            Assert.False(WorkerHeartbeatOptions.IsValid(new WorkerHeartbeatOptions { HeartbeatPath = Path.Combine(link, "heartbeat") }));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task StaleHeartbeatIsRemovedWhenFirstWriteFails()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-delete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "heartbeat");
        File.WriteAllText(path, "stale");
        var clock = new Mock<IClock>();
        clock.SetupGet(value => value.UtcNow).Throws(new IOException("simulated timestamp failure"));
        try
        {
            using var service = new WorkerHeartbeatService(Options.Create(new WorkerHeartbeatOptions
            {
                HeartbeatPath = path,
                HeartbeatIntervalSeconds = 1
            }), NullLogger<WorkerHeartbeatService>.Instance, clock.Object);
            await service.StartAsync(CancellationToken.None);
            Assert.False(File.Exists(path));
            await service.StopAsync(CancellationToken.None);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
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
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, "stale heartbeat");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeartbeatServiceLogsWhenWritingFails(bool blockedByDirectory)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-error-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger<WorkerHeartbeatService>>();
        var blockedPath = Path.Combine(dir, "blocked");
        if (blockedByDirectory) File.WriteAllText(blockedPath, "blocks directory creation");
        else Directory.CreateDirectory(blockedPath);
        var heartbeatPath = blockedByDirectory ? Path.Combine(blockedPath, "heartbeat") : blockedPath;
        try
        {
            using var service = new WorkerHeartbeatService(Options.Create(new WorkerHeartbeatOptions
            {
                HeartbeatPath = heartbeatPath,
                HeartbeatIntervalSeconds = 1
            }), logger.Object);
            await service.StartAsync(CancellationToken.None);
            Assert.Contains(logger.Invocations, invocation => invocation.Arguments.Count >= 5 &&
                invocation.Arguments[0] is Microsoft.Extensions.Logging.LogLevel.Warning &&
                invocation.Arguments[3] is IOException or UnauthorizedAccessException);
            await service.StopAsync(CancellationToken.None);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task HeartbeatServiceWritesOnPeriodicTick()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd-hb-periodic-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "worker-heartbeat");
        var stamp = new DateTimeOffset(2026, 12, 31, 5, 2, 0, TimeSpan.Zero);
        var clock = new Mock<IClock>();
        clock.SetupSequence(c => c.UtcNow).Returns(stamp).Returns(stamp.AddSeconds(1));
        try
        {
            using var service = new WorkerHeartbeatService(Options.Create(new WorkerHeartbeatOptions
            {
                HeartbeatPath = path,
                HeartbeatIntervalSeconds = 1
            }), NullLogger<WorkerHeartbeatService>.Instance, clock.Object);
            await service.StartAsync(CancellationToken.None);
            var timeout = Stopwatch.StartNew();
            while (File.ReadAllText(path) != stamp.AddSeconds(1).ToString("O") && timeout.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(TimeSpan.FromMilliseconds(25));
            Assert.Equal(stamp.AddSeconds(1).ToString("O"), File.ReadAllText(path));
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

    private static string[] ParseOrigins(IConfiguration configuration, string environmentName)
    {
        Assert.True(ServiceDesk.Api.Program.TryParseAllowedOrigins(configuration, MockEnvironment(environmentName), out var origins, out var error), error);
        return origins;
    }
}
