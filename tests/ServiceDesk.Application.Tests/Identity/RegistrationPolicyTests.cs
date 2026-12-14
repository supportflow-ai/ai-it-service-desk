using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public class RegistrationPolicyTests
{
    [Fact]
    public void ConfiguredRegistrationPolicy_Disabled_RejectsRegistration()
    {
        var policy = new ConfiguredRegistrationPolicy(Options.Create(new RegistrationOptions { Enabled = false }));

        var allowed = policy.IsAllowed("user@company.com", out var error);

        allowed.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ConfiguredRegistrationPolicy_AllowedDomains_ValidatesExactDomainCaseInsensitive()
    {
        var policy = new ConfiguredRegistrationPolicy(Options.Create(new RegistrationOptions
        {
            Enabled = true,
            AllowedDomains = ["company.com", "corp.vn"]
        }));

        policy.IsAllowed("alice@COMPANY.COM", out _).Should().BeTrue();
        policy.IsAllowed("mallory@evil.com", out _).Should().BeFalse();
        policy.IsAllowed("fake@sub.company.com", out _).Should().BeFalse();
    }

    [Fact]
    public async Task RegisterUserUseCase_PolicyRejects_DoesNotCallAccountGateway()
    {
        var gateway = new Mock<IAuthAccountGateway>(MockBehavior.Strict);
        var tokens = new Mock<IAccessTokenIssuer>(MockBehavior.Strict);
        var policy = new ConfiguredRegistrationPolicy(Options.Create(new RegistrationOptions { Enabled = false }));
        var sut = new RegisterUserUseCase(gateway.Object, tokens.Object, policy);

        var result = await sut.ExecuteAsync(new() { Email = "user@company.com", Password = "StrongPass!123", FullName = "User" });

        result.Succeeded.Should().BeFalse();
        gateway.VerifyNoOtherCalls();
    }
}
