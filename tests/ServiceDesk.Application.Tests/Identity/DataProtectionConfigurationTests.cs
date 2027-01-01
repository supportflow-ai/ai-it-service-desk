using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Identity;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class DataProtectionConfigurationTests
{
    [Fact]
    public void ConfiguredKeysPathPersistsAndReloadsKeysAcrossProviders()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sd-dp-test-{Guid.NewGuid():N}");
        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["DataProtection:KeysPath"] = tempDir,
                ["DataProtection:ApplicationName"] = "SupportFlow.TestApp"
            };

            string protectedValue;
            using (var first = BuildProvider(settings, "Production"))
            {
                var protector = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("cookie-test");
                protectedValue = protector.Protect("session-payload");
            }

            Assert.True(Directory.Exists(tempDir));
            Assert.NotEmpty(Directory.GetFiles(tempDir, "key-*.xml"));

            using (var second = BuildProvider(settings, "Production"))
            {
                var protector = second.GetRequiredService<IDataProtectionProvider>().CreateProtector("cookie-test");
                Assert.Equal("session-payload", protector.Unprotect(protectedValue));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("relative/keys")]
    [InlineData("./keys")]
    [InlineData("../keys")]
    public void RelativeKeysPathThrowsOptionsValidationException(string relativePath)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeysPath"] = relativePath
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(configuration));
    }

    [Fact]
    public void TraversalSegmentInAbsoluteKeysPathThrowsOptionsValidationException()
    {
        var root = Path.GetPathRoot(Path.GetTempPath()) ?? "/";
        var badPath = Path.Combine(root, "var", "keys", "..", "other");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeysPath"] = badPath
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(configuration));
    }

    [Fact]
    public void SymlinkKeysPathThrowsOptionsValidationException()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"sd-dp-symlink-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(baseDir, "real");
        var linkPath = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);
        try
        {
            try
            {
                Directory.CreateSymbolicLink(linkPath, targetDir);
            }
            catch (Exception linkError) when (linkError is UnauthorizedAccessException or IOException)
            {
                // Môi trường không cấp quyền tạo symlink (ví dụ Windows không bật Developer Mode).
                if (OperatingSystem.IsWindows()) return;
                throw;
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DataProtection:KeysPath"] = linkPath
                })
                .Build();

            var services = new ServiceCollection().AddLogging();
            var ex = Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(configuration));
            Assert.Contains("symbolic link", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        }
    }

    [Fact]
    public void SymlinkKeysPathWithTrailingSeparatorThrowsOptionsValidationException()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"sd-dp-symlink-trailing-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(baseDir, "real");
        var linkPath = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);
        try
        {
            try { Directory.CreateSymbolicLink(linkPath, targetDir); }
            catch (Exception linkError) when (linkError is UnauthorizedAccessException or IOException)
            {
                if (OperatingSystem.IsWindows()) return;
                throw;
            }

            var withSeparator = linkPath + Path.DirectorySeparatorChar;
            var settings = new Dictionary<string, string?> { ["DataProtection:KeysPath"] = withSeparator };
            var services = new ServiceCollection().AddLogging();
            var ex = Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(
                new ConfigurationBuilder().AddInMemoryCollection(settings).Build()));
            Assert.Contains("symbolic link", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        }
    }

    [Fact]
    public void RegularFileKeysPathThrowsOptionsValidationException()
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"sd-dp-file-{Guid.NewGuid():N}");
        File.WriteAllText(filePath, "not a directory");
        try
        {
            var settings = new Dictionary<string, string?> { ["DataProtection:KeysPath"] = filePath };
            var services = new ServiceCollection().AddLogging();
            Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(
                new ConfigurationBuilder().AddInMemoryCollection(settings).Build()));
        }
        finally { File.Delete(filePath); }
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("bad\0path")]
    public void InvalidKeysPathThrowsOptionsValidationException(string path)
    {
        var services = new ServiceCollection().AddLogging();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:KeysPath"] = path
        }).Build();
        Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(config));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NullOrEmptyKeysPathIsUnconfigured(string? path)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:KeysPath"] = path
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.ConfigureIdentityDataProtection(config);
    }

    [Fact]
    public void ParentDirectorySymlinkKeysPathThrowsOptionsValidationException()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"sd-dp-parent-link-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(baseDir, "target");
        var linkDir = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);
        try
        {
            try { Directory.CreateSymbolicLink(linkDir, targetDir); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (OperatingSystem.IsWindows()) return;
                throw;
            }
            var services = new ServiceCollection().AddLogging();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeysPath"] = Path.Combine(linkDir, "keys")
            }).Build();
            var error = Assert.Throws<OptionsValidationException>(() => services.ConfigureIdentityDataProtection(config));
            Assert.Contains("symbolic link", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true); }
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    public void MissingKeysPathWarnsOnlyOutsideDevelopmentAndTesting(string environmentName, bool expectsWarning)
    {
        var loggerProvider = new CapturingLoggerProvider();
        using var provider = BuildProvider(new Dictionary<string, string?>(), environmentName, loggerProvider);

        provider.LogDataProtectionWarningIfUnconfigured();

        var hasWarning = loggerProvider.Entries.Any(entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("DataProtection:KeysPath", StringComparison.Ordinal));
        Assert.Equal(expectsWarning, hasWarning);
    }

    private static ServiceProvider BuildProvider(
        Dictionary<string, string?> settings,
        string environmentName,
        ILoggerProvider? loggerProvider = null)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(environmentName);
        environment.SetupGet(value => value.ContentRootPath).Returns(Path.GetTempPath());

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection()
            .AddLogging(builder =>
            {
                if (loggerProvider is not null) builder.AddProvider(loggerProvider);
            })
            .AddSingleton(environment.Object);
        services.ConfigureIdentityDataProtection(configuration);
        return services.BuildServiceProvider();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);
        public void Dispose() { }

        private sealed class CapturingLogger(ConcurrentQueue<(LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => entries.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
