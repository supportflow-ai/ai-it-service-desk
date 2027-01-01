using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Options;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity;

public static partial class IdentityModule
{
    /// <summary>Đăng ký xác thực JWT cho host HTTP, dùng cùng cấu hình với trình cấp token.</summary>
    public static IServiceCollection AddIdentityAuthentication(this IServiceCollection services)
    {
        services.TryAddScoped<IAccessTokenRevocationStore, PostgresAccessTokenRevocationStore>();
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, configured) =>
            {
                var jwt = configured.Value;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = AccessTokenRevocationPolicy.AccessTokenClockSkew,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    RoleClaimType = ClaimTypes.Role,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SecretKey))
                };
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var header = context.Request.Headers.Authorization.ToString();
                        if (header.StartsWith("Bearer web-", StringComparison.OrdinalIgnoreCase))
                        {
                            context.Token = Presentation.BrowserSession.Read(context.HttpContext, header[7..], false, out _);
                            if (context.Token is null) context.Fail("Phiên trình duyệt không hợp lệ.");
                        }
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = async context =>
                    {
                        var dbContext = context.HttpContext.RequestServices.GetRequiredService<DbContext>();

                        var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                        if (string.IsNullOrWhiteSpace(userId))
                        {
                            context.Fail("Token thiếu thông tin định danh người dùng.");
                            return;
                        }

                        var tokenStamp = context.Principal?.FindFirstValue(JwtTokenGenerator.SecurityStampClaimType);
                        var currentStamp = await dbContext.Set<IdentityUser>()
                            .AsNoTracking()
                            .Where(u => u.Id == userId)
                            .Select(u => u.SecurityStamp)
                            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);

                        if (string.IsNullOrWhiteSpace(currentStamp) || string.IsNullOrWhiteSpace(tokenStamp) ||
                            !string.Equals(currentStamp, tokenStamp, StringComparison.Ordinal))
                        {
                            context.Fail("Token đã bị thu hồi hoặc thông tin bảo mật đã thay đổi.");
                            return;
                        }

                        var jti = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Jti);
                        if (string.IsNullOrWhiteSpace(jti))
                        {
                            context.Fail("Access token không có jti.");
                            return;
                        }

                        var revocations = context.HttpContext.RequestServices.GetRequiredService<IAccessTokenRevocationStore>();
                        if (await revocations.IsRevokedAsync(jti, context.HttpContext.RequestAborted))
                        {
                            context.Fail("Access token has been revoked.");
                            return;
                        }

                        var sidClaims = context.Principal?.FindAll(JwtTokenGenerator.SessionIdClaimType).ToArray() ?? [];
                        if (sidClaims.Length > 1)
                        {
                            context.Fail("Phiên đăng nhập không hợp lệ.");
                            return;
                        }
                        if (sidClaims.Length == 1)
                        {
                            if (!Guid.TryParseExact(sidClaims[0].Value, "D", out var familyId) || familyId == Guid.Empty)
                            {
                                context.Fail("Phiên đăng nhập không hợp lệ.");
                                return;
                            }

                            var now = context.HttpContext.RequestServices.GetRequiredService<IClock>().UtcNow.UtcDateTime;
                            var isActive = await dbContext.Set<RefreshToken>()
                                .AsNoTracking()
                                .AnyAsync(r => r.UserId == userId && r.FamilyId == familyId && r.RevokedAt == null && r.ExpiresAt > now,
                                    context.HttpContext.RequestAborted);
                            if (!isActive)
                            {
                                context.Fail("Phiên đăng nhập đã bị thu hồi hoặc hết hạn.");
                                return;
                            }
                        }
                    }
                };
            });
        return services;
    }
}
