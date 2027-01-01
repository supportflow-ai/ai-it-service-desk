using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

/// <summary>Chọn kênh gửi OTP theo cấu hình, kiểm tra cấu hình SMTP và nội dung email.</summary>
public sealed class OtpSenderSelectionTests
{
    private static ServiceProvider Build(Dictionary<string, string?> settings, string environmentName = "Development")
    {
        // Host thật luôn đăng ký IHostEnvironment; validator SMTP và JWT cần nó.
        var environment = new Moq.Mock<Microsoft.Extensions.Hosting.IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(environmentName);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton(environment.Object);
        services.AddIdentityInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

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
    public void ProductionRequiresADeliveryChannel(string environmentName, string? host, bool valid)
    {
        using var provider = Build(new()
        {
            ["Email:Smtp:Host"] = host,
            ["Email:Smtp:FromAddress"] = "no-reply@test.invalid"
        }, environmentName);

        var failure = Record.Exception(() => provider.GetRequiredService<IOptions<SmtpEmailOptions>>().Value);

        if (valid) Assert.Null(failure);
        else Assert.IsType<OptionsValidationException>(failure);
    }

    [Fact]
    public void WithoutSmtpHostOtpIsNotSent()
    {
        using var provider = Build([]);
        Assert.IsType<NoOpOtpSender>(provider.GetRequiredService<IOtpSender>());
    }

    [Fact]
    public void WithSmtpHostOtpIsSentBySmtp()
    {
        using var provider = Build(new()
        {
            ["Email:Smtp:Host"] = "smtp.test.invalid",
            ["Email:Smtp:FromAddress"] = "no-reply@test.invalid"
        });
        Assert.IsType<SmtpOtpSender>(provider.GetRequiredService<IOtpSender>());
    }

    [Fact]
    public void ConfiguredSmtpRequiresValidSenderAndPasswordForUser()
    {
        var result = new SmtpEmailOptionsValidator().Validate(null, new SmtpEmailOptions
        {
            Host = "smtp.test.invalid", Port = 0, FromAddress = "not-an-email", UserName = "mailer"
        });

        Assert.True(result.Failed);
        Assert.Equal(3, result.Failures!.Count());
    }

    [Fact]
    public void UnconfiguredSmtpIsValid() =>
        Assert.True(new SmtpEmailOptionsValidator().Validate(null, new SmtpEmailOptions()).Succeeded);

    [Fact]
    public void ResetEmailCarriesCodeAndExpiry()
    {
        var options = new SmtpEmailOptions { Host = "smtp.test.invalid", FromAddress = "no-reply@test.invalid", FromName = "SupportFlow" };

        using var message = PasswordResetEmail.Create(options, "user@test.invalid", "123456",
            new DateTime(2026, 11, 7, 9, 15, 0, DateTimeKind.Utc));

        Assert.Equal("user@test.invalid", Assert.Single(message.To).Address);
        Assert.Equal("no-reply@test.invalid", message.From!.Address);
        Assert.Equal(PasswordResetEmail.Subject, message.Subject);
        Assert.Contains("123456", message.Body, StringComparison.Ordinal);
        Assert.Contains("09:15 UTC 07/11/2026", message.Body, StringComparison.Ordinal);
        Assert.False(message.IsBodyHtml);
    }

    [Fact]
    public void EmailVerificationEmailUsesItsOwnMessageBody()
    {
        var options = new SmtpEmailOptions { Host = "smtp.test.invalid", FromAddress = "no-reply@test.invalid" };

        using var message = EmailVerificationEmail.Create(options, "user@test.invalid", "123456",
            new DateTime(2026, 11, 7, 9, 15, 0, DateTimeKind.Utc));

        Assert.Equal(EmailVerificationEmail.Subject, message.Subject);
        Assert.Contains("Mã xác thực email", message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("đặt lại mật khẩu", message.Body, StringComparison.Ordinal);
        Assert.Contains("123456", message.Body, StringComparison.Ordinal);
    }

}
