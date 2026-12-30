using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

/// <summary>
/// Trình tạo mã xác thực JWT Bearer Token theo cấu hình JwtOptions.
/// </summary>
internal sealed class JwtTokenGenerator : IAccessTokenIssuer
{
    internal const string SecurityStampClaimType = "security_stamp";
    internal const string SessionIdClaimType = "sid";

    private readonly JwtOptions _options;
    private readonly IClock _clock;

    public JwtTokenGenerator(IOptions<JwtOptions> options, IClock clock)
    {
        _options = options.Value;
        _clock = clock;
    }

    /// <summary>
    /// Tạo JWT token chứa User ID, Email và danh sách vai trò (Role claims).
    /// </summary>
    public string GenerateToken(UserInfo user) => GenerateToken(user, null);

    public string GenerateToken(UserInfo user, Guid? sessionFamilyId)
    {
        if (sessionFamilyId == Guid.Empty)
            throw new ArgumentException("Session family id must not be empty.", nameof(sessionFamilyId));

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.UserId),
            new(ClaimTypes.Email, user.Email ?? string.Empty),
            new(JwtRegisteredClaimNames.Sub, user.UserId),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        if (!string.IsNullOrWhiteSpace(user.SecurityStamp))
        {
            claims.Add(new Claim(SecurityStampClaimType, user.SecurityStamp));
        }

        if (sessionFamilyId is { } familyId)
        {
            claims.Add(new Claim(SessionIdClaimType, familyId.ToString("D")));
        }

        if (!string.IsNullOrWhiteSpace(user.FullName))
        {
            claims.Add(new Claim(ClaimTypes.Name, user.FullName));
        }

        foreach (var role in user.Roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SecretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            expires: _clock.UtcNow.UtcDateTime.AddMinutes(_options.ExpiryMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
