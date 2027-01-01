using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Notifications;
using ServiceDesk.Modules.Notifications.Infrastructure.Options;
using Xunit;

namespace ServiceDesk.Application.Tests.Notifications;

public sealed class NotificationSmtpValidationTests
{
    [Theory]
    [InlineData("Production", null, false)]
    [InlineData("Production", "", false)]
    [InlineData("Production", "smtp.test.invalid", true)]
    [InlineData("Development", null, true)]
    [InlineData("Testing", null, true)]
    [InlineData("Staging", null, false)]
    [InlineData("Staging", "   ", false)]
    [InlineData("Production", "   ", false)]
    [InlineData("Development", "   ", true)]
    [InlineData("Testing", "   ", true)]
    [InlineData("UAT", null, false)]
    public void ProductionRequiresNotificationSmtpHost(string environmentName, string? host, bool valid)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(environmentName);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Smtp:Host"] = host,
                ["Email:Smtp:FromAddress"] = "no-reply@test.invalid"
            })
            .Build();
        var services = new ServiceCollection().AddLogging().AddSingleton(environment.Object);
        services.AddNotificationsWorker(configuration);

        using var provider = services.BuildServiceProvider();
        var failure = Record.Exception(() => provider.GetRequiredService<IOptions<NotificationSmtpOptions>>().Value);

        if (valid) Assert.Null(failure);
        else Assert.IsType<OptionsValidationException>(failure);
    }
}
