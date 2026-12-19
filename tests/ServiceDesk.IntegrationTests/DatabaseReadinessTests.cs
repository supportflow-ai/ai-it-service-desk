using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ServiceDesk.Platform;
using Testcontainers.PostgreSql;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class DatabaseReadinessTests
{
    [Fact]
    public async Task StalledDatabaseBecomesUnhealthyWithinProbeBudgetAndRecovers()
    {
        await using var postgres = new PostgreSqlBuilder(TestPostgresImages.PgVector17).Build();
        await postgres.StartAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = postgres.GetConnectionString()
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration).AddBackendHealthChecks();
        await using var provider = services.BuildServiceProvider();
        var health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);

        Task<HealthReport>? pending = null;
        await postgres.PauseAsync();
        try
        {
            pending = health.CheckHealthAsync();
            var report = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HealthStatus.Unhealthy, report.Status);
        }
        finally
        {
            await postgres.UnpauseAsync();
            if (pending is not null) await pending.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);
    }
}
