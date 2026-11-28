using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ServiceDesk.Platform;
using Xunit;

namespace ServiceDesk.IntegrationTests;

public sealed class StartupConfigurationTests
{
    [Fact]
    public async Task ValidDatabaseConfigurationStartsWithoutContactingDependency()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "Host=database.test.invalid;Port=1;Database=offline;Username=offline"
        });
        builder.Services.AddPersistence(builder.Configuration);
        using var host = builder.Build();
        await host.StartAsync();
        await host.StopAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Password=private-config-sentinel")]
    [InlineData("Host=localhost;Unknown=private-config-sentinel")]
    [InlineData("Host=localhost;Port=70000;Password=private-config-sentinel")]
    public async Task InvalidDatabaseFailsStartupWithoutExposingCredentials(string connectionString)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = connectionString
        });
        builder.Services.AddPersistence(builder.Configuration);
        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains("Database:ConnectionString", exception.Message);
        Assert.DoesNotContain("private-config-sentinel", exception.ToString());
    }

    [Theory]
    [InlineData("", "", "", "default-bucket")]
    [InlineData("http://localhost:9000", "synthetic-id", "private-config-sentinel", "test-bucket")]
    public async Task OptionalOrValidOfflineStorageStartsWithoutContactingDependency(
        string endpoint, string accessKey, string secretKey, string bucket)
    {
        using var host = StorageHost(endpoint, accessKey, secretKey, bucket);
        await host.StartAsync();
        await host.StopAsync();
    }

    [Theory]
    [InlineData("not-a-uri", "synthetic-id", "private-config-sentinel", "test-bucket")]
    [InlineData("ftp://storage.invalid", "synthetic-id", "private-config-sentinel", "test-bucket")]
    [InlineData("https://storage.invalid/path", "synthetic-id", "private-config-sentinel", "test-bucket")]
    [InlineData("https://user:password@storage.invalid", "synthetic-id", "private-config-sentinel", "test-bucket")]
    [InlineData("https://storage.invalid?secret=private-config-sentinel", "synthetic-id", "secret", "test-bucket")]
    [InlineData("https://storage.invalid", "", "private-config-sentinel", "test-bucket")]
    [InlineData("", "synthetic-id", "private-config-sentinel", "test-bucket")]
    [InlineData("https://storage.invalid", "synthetic-id", "", "test-bucket")]
    [InlineData("https://storage.invalid", "synthetic-id", "private-config-sentinel", "")]
    public async Task InvalidStorageFailsStartupWithoutExposingCredentials(
        string endpoint, string accessKey, string secretKey, string bucket)
    {
        using var host = StorageHost(endpoint, accessKey, secretKey, bucket);
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains("R2", exception.Message);
        Assert.DoesNotContain("private-config-sentinel", exception.ToString());
    }

    private static IHost StorageHost(string endpoint, string accessKey, string secretKey, string bucket)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["R2:Endpoint"] = endpoint,
            ["R2:AccessKeyId"] = accessKey,
            ["R2:SecretAccessKey"] = secretKey,
            ["R2:Bucket"] = bucket
        });
        builder.Services.AddStorage(builder.Configuration);
        return builder.Build();
    }
}
