using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Platform.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace ServiceDesk.IntegrationTests;

/// <summary>
/// Custom WebApplicationFactory that uses a real PostgreSQL container via Testcontainers.
/// Shared across all integration tests via IClassFixture.
/// </summary>
public class ServiceDeskWebApplicationFactory : WebApplicationFactory<ServiceDesk.Api.Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(TestPostgresImages.PgVector17)
        .WithDatabase("servicedesk_test")
        .WithUsername("test")
        .WithPassword("test")
        .Build();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Override the Database:ConnectionString config key so the NpgSql health check
        // registered in Program.cs reads the Testcontainer endpoint, not the real DB config.
        // Safe: ConfigureWebHost runs lazily during CreateClient(), which xUnit always calls
        // after IAsyncLifetime.InitializeAsync() has finished starting the container.
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = _postgres.GetConnectionString(),
                ["Auth:RequireEmailVerification"] = "false"
            });
        });

        builder.ConfigureServices(services =>
        {
                services.AddTestOtpKey();
            // Remove the existing DbContext registration
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();

            // Add DbContext using the Testcontainer connection string
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseNpgsql(_postgres.GetConnectionString()));

            // Remove real Object Storage registration — not available in test environment
            var storageDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(IObjectStorageService));

            if (storageDescriptor != null)
                services.Remove(storageDescriptor);

            // Register stub implementations for tests
            services.AddSingleton<IObjectStorageService, TestObjectStorageService>();
        });

        builder.UseEnvironment("Development");
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await TestDatabase.PrepareAsync(_postgres.GetConnectionString(), demo: true);
    }

    public new async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }

    /// <summary>
    /// Stub object storage for integration tests — no real R2 object storage needed.
    /// </summary>
    private sealed class TestObjectStorageService : IObjectStorageService
    {
        public string DefaultBucket => "servicedesk-test";
        public int UploadExpirySeconds => 900;
        public int DownloadExpirySeconds => 300;
        public Task<PresignedUpload> CreateUploadAsync(string bucket, string key, string contentType, long size, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(new PresignedUpload($"https://test-storage/{bucket}", expiresAtUtc, new Dictionary<string, string> { ["Content-Type"] = contentType }, new Dictionary<string, string> { ["key"] = key }));
        public Task<StoredObject?> StatAsync(string bucket, string key, CancellationToken cancellationToken = default)
            => Task.FromResult<StoredObject?>(null);
        public Task<StorageObjectPage> ListAsync(string bucket, string prefix, string? continuationToken, CancellationToken cancellationToken = default) => Task.FromResult(new StorageObjectPage([], null));
        public Task<byte[]> ReadAsync(string bucket, string key, string expectedETag, int maxBytes, CancellationToken cancellationToken = default) => throw new NotSupportedException("Use the storage/scanner fixture for content tests.");
        public Task<byte[]> ReadPrefixAsync(string bucket, string key, string expectedETag, int maxBytes, CancellationToken cancellationToken = default) => throw new NotSupportedException("Use the storage/scanner fixture for content tests.");
        public Task CopyAsync(string bucket, string source, string destination, string expectedETag, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string bucket, string key, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string> GetPresignedDownloadUrlAsync(
            string bucketName, string objectName, int expiryInSeconds = 300,
            CancellationToken cancellationToken = default, bool inline = false)
            => Task.FromResult($"https://test-storage/{bucketName}/{objectName}");
    }
}
