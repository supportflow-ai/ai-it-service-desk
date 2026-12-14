using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Persistence;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity;

public static partial class IdentityModule
{
    /// <summary>Đăng ký xác thực JWT cho host HTTP, dùng cùng cấu hình với trình cấp token.</summary>
    public static IServiceCollection AddIdentityAuthentication(this IServiceCollection services)
    {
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
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    RoleClaimType = ClaimTypes.Role,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SecretKey))
                };
                options.Events = new JwtBearerEvents
                {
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
                        }
                    }
                };
            });
        return services;
    }
}
