using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using ServiceDesk.Platform.Persistence;
using Xunit;
namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class StartupBoundaryTests
{
    [Theory]
    [InlineData("")] [InlineData("short")] [InlineData("CHANGE_ME_development_secret_key_at_least_32_chars")]
    public void ProductionRejectsMissingShortOrSampleSigningKey(string secret)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.EnvironmentName).Returns("Production");
        Assert.True(new JwtOptionsValidator(environment.Object).Validate(null, new JwtOptions { SecretKey = secret }).Failed);
    }

    [Fact]
    public async Task ApiStartsWithoutDatabase_DoesNotMigrateOrSeed_AndLivenessIsHealthy()
    {
        await using var factory = new Factory("valid_production_signing_key_0123456789abcdef");
        using var client = factory.CreateClient();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service.GetType().Name.Contains("Seeder"));
        using var scope = factory.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ChangeTracker.Entries());
    }

    [Fact]
    public void ApiStartupFailsForProductionSampleKey()
    {
        using var factory = new Factory("CHANGE_ME_development_secret_key_at_least_32_chars");
        Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
    }

[Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public void ApiStartupFailsWhenOtpKeyIsMissingOrInvalid(string key)
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", key);
        Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
    }

[Fact]
    public async Task ForgotPasswordCannotAcknowledgeARequestThatWasNotPersisted()
    {
        await using var factory = new Factory("valid_production_signing_key_0123456789abcdef");
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "durable@test.invalid" });
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Npgsql", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ForgotPasswordCannotAcknowledgeAnEmptyEmail()
    {
        await using var factory = new Factory("valid_production_signing_key_0123456789abcdef");
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = " " });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void ApiStartupFailsWhenAllowedOriginsMissingInProduction()
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: null);
        var ex = Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiStartupFailsWhenAllowedOriginsMissingInStaging()
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: null, environmentName: "Staging");
        var ex = Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiStartupFailsWhenAllowedOriginsMissingInCustomEnvironment()
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: null, environmentName: "UAT");
        var ex = Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiStartupFailsWhenSmtpHostMissingInStaging()
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", smtpHost: "", environmentName: "Staging");
        Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
    }

    [Fact]
    public void ApiStartupRejectsHttpOriginInProductionButAllowsItInStaging()
    {
        using var production = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: "http://app.test.invalid");
        Assert.ThrowsAny<OptionsValidationException>(() => production.CreateClient());

        using var staging = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: "http://app.test.invalid", environmentName: "Staging");
        using var client = staging.CreateClient();
        Assert.NotNull(client);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void ApiCorsOptionsUseLocalhostFallbackOnlyInDevelopmentAndTesting(string environmentName)
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef",
            allowedOrigin: environmentName == "Development" ? "" : null, environmentName: environmentName);
        var options = factory.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>>().Value;
        Assert.Equal(["http://localhost:5173"], options.GetPolicy(options.DefaultPolicyName)!.Origins);
    }

    [Theory]
    [InlineData("ftp://app.example")]
    [InlineData("*")]
    [InlineData("https://user:pass@app.example")]
    [InlineData("https://app.example/path")]
    [InlineData("https://app.example?a=1")]
    [InlineData("https://app.example#frag")]
    [InlineData(" https://app.example ")]
    [InlineData("https://a.example, https://b.example")]
    [InlineData("\thttps://app.example")]
    [InlineData("https://app.example\n")]
    public void ApiStartupFailsWhenAllowedOriginIsInvalidInProduction(string origin)
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", allowedOrigin: origin);
        var ex = Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("AllowedOrigins", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("pass", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiStartupFailsWhenSmtpHostMissingInProduction()
    {
        using var factory = new Factory("valid_production_signing_key_0123456789abcdef", smtpHost: "");
        Assert.ThrowsAny<OptionsValidationException>(() => factory.CreateClient());
    }

    private sealed class Factory(
        string secret,
        string? otpKey = null,
        string? allowedOrigin = "https://app.test.invalid",
        string smtpHost = "smtp.test.invalid",
        string environmentName = "Production") : WebApplicationFactory<ServiceDesk.Api.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environmentName);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["Jwt:SecretKey"] = secret,
                    ["Otp:Key"] = otpKey ?? OtpTestSettings.Key,
                    ["Email:Smtp:Host"] = smtpHost,
                    ["Email:Smtp:FromAddress"] = "no-reply@test.invalid",
                    ["Database:ConnectionString"] = "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;Password=test;Timeout=1"
                };
                if (allowedOrigin is not null) settings["AllowedOrigins:0"] = allowedOrigin;
                configuration.AddInMemoryCollection(settings);
            });
        }
    }
}
