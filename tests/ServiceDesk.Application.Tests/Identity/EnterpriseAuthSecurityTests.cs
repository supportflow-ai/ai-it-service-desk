using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Authorization;
using Moq;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class EnterpriseAuthSecurityTests
{
    [Fact]
    public void TotpAuthenticator_MatchesRfc6238Sha1Vector()
    {
        const string secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

        Assert.Equal("287082", TotpAuthenticator.Generate(secret, 1));
        Assert.Equal(1, TotpAuthenticator.FindMatchingStep(secret, "287082", DateTime.UnixEpoch.AddSeconds(59)));
    }

    [Fact]
    public void TotpAuthenticator_RejectsNullOrWhitespaceCodes()
    {
        const string secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

        Assert.Null(TotpAuthenticator.FindMatchingStep(secret, null!, DateTime.UnixEpoch));
        Assert.Null(TotpAuthenticator.FindMatchingStep(secret, "  ", DateTime.UnixEpoch));
    }

    [Fact]
    public void TotpAuthenticator_CreatesTwentyByteBase32Secret()
    {
        var secret = TotpAuthenticator.NewSecret();

        Assert.Equal(32, secret.Length);
        Assert.All(secret, character => Assert.Contains(character, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
    }

    [Fact]
    public void MfaSecretProtector_EncryptsSecretAndBindsItToUser()
    {
        var options = Options.Create(new OtpProtectionOptions
        {
            Key = Convert.ToBase64String(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray())
        });
        var protector = new MfaSecretProtector(options);
        const string secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

        var encrypted = protector.Protect("user-1", secret);

        Assert.DoesNotContain(secret, encrypted, StringComparison.Ordinal);
        Assert.Equal(secret, protector.Unprotect("user-1", encrypted));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect("user-2", encrypted));
    }

    [Fact]
    public async Task VerifyEmailUseCase_RejectsMalformedCodesBeforeCallingGateway()
    {
        var gateway = Moq.Mock.Of<IEmailVerificationGateway>();
        var protector = Moq.Mock.Of<IOtpCodeProtector>();
        var clock = Moq.Mock.Of<ServiceDesk.SharedKernel.Application.Abstractions.IClock>();
        var useCase = new VerifyEmailUseCase(gateway, protector, clock);

        var verified = await useCase.ExecuteAsync(new("person@example.test", "12x"));

        Assert.False(verified);
        Moq.Mock.Get(gateway).Verify(value => value.VerifyAsync(
            Moq.It.IsAny<string>(), Moq.It.IsAny<string>(), Moq.It.IsAny<DateTime>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Never);
    }

    [Fact]
    public async Task VerifyEmailUseCase_TrimsCodeBeforeCheckingItsLength()
    {
        var gateway = new Moq.Mock<IEmailVerificationGateway>();
        gateway.Setup(value => value.VerifyAsync("person@example.test", "verified-hash", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var protector = new Moq.Mock<IOtpCodeProtector>();
        protector.Setup(value => value.Hash("person@example.test", "EmailVerification", "123456")).Returns("verified-hash");
        var clock = new Moq.Mock<ServiceDesk.SharedKernel.Application.Abstractions.IClock>();
        clock.SetupGet(value => value.UtcNow).Returns(DateTimeOffset.UtcNow);
        var useCase = new VerifyEmailUseCase(gateway.Object, protector.Object, clock.Object);

        var verified = await useCase.ExecuteAsync(new(" person@example.test ", " 123456 "));

        Assert.True(verified);
        protector.Verify(value => value.Hash("person@example.test", "EmailVerification", "123456"), Moq.Times.Once);
    }

    [Fact]
    public async Task IssueEmailVerificationUseCase_QueuesTheRequestWithoutLookingUpTheAccount()
    {
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        var clock = new Moq.Mock<ServiceDesk.SharedKernel.Application.Abstractions.IClock>();
        clock.SetupGet(value => value.UtcNow).Returns(now);
        var gateway = new Moq.Mock<IEmailVerificationGateway>();
        gateway.Setup(value => value.IssueAsync("person@example.test", It.IsAny<Guid>(), now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var useCase = new IssueEmailVerificationUseCase(gateway.Object, clock.Object);

        var issued = await useCase.IssueAsync(" Person@Example.Test ");

        Assert.True(issued);
        gateway.Verify(value => value.IssueAsync("person@example.test", It.IsAny<Guid>(), now.UtcDateTime,
            It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact]
    public void SecurityAuditLog_CleansControlCharactersAndBoundsClientMetadata()
    {
        var audit = SecurityAuditLog.Create("LoginFailed", null, null, "Failure", "1.2.3.4\r\nInjected",
            new string('x', 300) + "\u0001", null, DateTime.UtcNow);

        Assert.Equal("1.2.3.4Injected", audit.IpAddress);
        Assert.Equal(256, audit.UserAgent!.Length);
        Assert.DoesNotContain(audit.UserAgent, char.IsControl);
    }

    [Fact]
    public async Task SessionManagementScopesCurrentSessionLookupToTheAuthenticatedUser()
    {
        var userId = Guid.NewGuid().ToString();
        var familyId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var actor = Moq.Mock.Of<ServiceDesk.SharedKernel.Application.Abstractions.ICurrentUser>(user =>
            user.IsAuthenticated && user.UserId == userId);
        var clock = new Moq.Mock<ServiceDesk.SharedKernel.Application.Abstractions.IClock>();
        clock.SetupGet(value => value.UtcNow).Returns(now);
        var store = new Moq.Mock<IRefreshTokenStore>();
        var token = RefreshToken.Issue(userId, "session-hash", now.UtcDateTime);
        familyId = token.FamilyId;
        store.Setup(value => value.FindByHashAsync(Moq.It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        store.Setup(value => value.GetActiveSessionsAsync(userId, familyId, now.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<SessionInfo>());
        var useCase = new SessionManagementUseCase(store.Object, actor, clock.Object);

        var sessions = await useCase.ListAsync("raw-refresh-token");

        Assert.Empty(sessions);
        store.Verify(value => value.GetActiveSessionsAsync(userId, familyId, now.UtcDateTime, It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact]
    public async Task SecurityAuditQueriesRejectOverflowAndForceOwnUserScope()
    {
        var userId = Guid.NewGuid().ToString();
        var actor = Moq.Mock.Of<ServiceDesk.SharedKernel.Application.Abstractions.ICurrentUser>(user =>
            user.IsAuthenticated && user.UserId == userId && user.IsInRole(RoleNames.Admin));
        var page = new SecurityAuditLogPage([], 1, 50, 0);
        var store = new Moq.Mock<ISecurityAuditLogStore>();
        store.Setup(value => value.ListAsync(Moq.It.IsAny<SecurityAuditQuery>(), userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(page);
        var useCases = new SecurityAuditQueryUseCases(store.Object, actor);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => useCases.ExecuteAsync(
            new SecurityAuditQuery(int.MaxValue, 100)));
        var result = await ((IGetOwnSecurityEvents)useCases).ExecuteAsync(
            new SecurityAuditQuery(UserId: "other-user"));

        Assert.Same(page, result);
        store.Verify(value => value.ListAsync(Moq.It.Is<SecurityAuditQuery>(query => query.UserId == null),
            userId, It.IsAny<CancellationToken>()), Moq.Times.Once);
    }
}
