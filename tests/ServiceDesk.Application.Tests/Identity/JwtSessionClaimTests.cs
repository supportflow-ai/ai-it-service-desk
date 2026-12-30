using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.Application.Tests.Identity;

public sealed class JwtSessionClaimTests
{
    [Fact]
    public void GenerateToken_RejectsEmptySessionFamily()
    {
        var clock = new Mock<IClock>();
        clock.SetupGet(value => value.UtcNow).Returns(DateTimeOffset.UtcNow);
        var generator = new JwtTokenGenerator(Options.Create(new JwtOptions
        {
            SecretKey = "0123456789abcdef0123456789abcdef"
        }), clock.Object);
        var user = new UserInfo { UserId = "user-1", Email = "user@example.test" };

        var exception = Assert.Throws<ArgumentException>(() => generator.GenerateToken(user, Guid.Empty));

        Assert.Equal("sessionFamilyId", exception.ParamName);
    }

    [Fact]
    public void GenerateToken_EmitsSidOnlyWhenSessionFamilyIsProvided()
    {
        var clock = new Mock<IClock>();
        clock.SetupGet(value => value.UtcNow).Returns(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var generator = new JwtTokenGenerator(Options.Create(new JwtOptions
        {
            SecretKey = "0123456789abcdef0123456789abcdef",
            Issuer = "tests",
            Audience = "tests"
        }), clock.Object);
        var user = new UserInfo { UserId = "user-1", Email = "user@example.test" };
        var familyId = Guid.NewGuid();

        var withSession = new JwtSecurityTokenHandler().ReadJwtToken(generator.GenerateToken(user, familyId));
        var standalone = new JwtSecurityTokenHandler().ReadJwtToken(generator.GenerateToken(user));

        Assert.Equal(familyId.ToString("D"), Assert.Single(withSession.Claims, claim => claim.Type == "sid").Value);
        Assert.DoesNotContain(standalone.Claims, claim => claim.Type == "sid");
    }
}
