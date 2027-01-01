using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapSessionEndpoints(RouteGroupBuilder group)
    {
        // POST /api/auth/register: Đăng ký tài khoản người dùng mới (mặc định gán vai trò Requester)
        group.MapPost("/register", async (
            HttpContext context,
            [FromBody] RegisterRequest request,
            IRegisterUser registerUser,
            IIssueEmailVerification issueEmailVerification,
            IAuthPolicy authPolicy,
            CancellationToken ct) =>
        {
            var result = await registerUser.ExecuteAsync(request, ct, authPolicy.RequireEmailVerification);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            if (result.RequiresEmailVerification)
                await issueEmailVerification.IssueAsync(request.Email, ct);

            var response = new AuthSessionResponse(result.Token, result.RefreshToken, result.User,
                RequiresEmailVerification: result.RequiresEmailVerification, RequiresMfa: false);
            return Results.Created("/api/auth/me", result.RequiresEmailVerification ? response : BrowserSession.Issue(context, response));
        })
        .WithName("Register")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<RegisterRequest>(AuthEmailOperation.Register, r => r.Email)
        .Produces<AuthSessionResponse>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // POST /api/auth/login: Đăng nhập hệ thống bằng email và mật khẩu (trả về JWT Bearer Token & Refresh Token)
        group.MapPost("/login", async (
            HttpContext context,
            [FromBody] LoginRequest request,
            ILoginUser loginUser,
            IAuthPolicy authPolicy,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await loginUser.ExecuteAsync(request, ct, authPolicy.RequireEmailVerification,
                BrowserSession.Requested(context), context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
            if (result.RequiresEmailVerification)
                return Results.Json(new { error = "EmailNotVerified" }, statusCode: StatusCodes.Status403Forbidden);
            if (!result.Succeeded)
            {
                return Results.Unauthorized();
            }

            if (result.RequiresMfa)
                return Results.Ok(new AuthSessionResponse(null, null, null, false, true, result.MfaChallengeToken, result.MfaChallengeExpiresInSeconds));

            return Results.Ok(BrowserSession.Issue(context,
                new AuthSessionResponse(result.Token!, result.RefreshToken, result.User!, RequiresEmailVerification: false, RequiresMfa: false)));
        })
        .WithName("Login")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<LoginRequest>(AuthEmailOperation.Login, r => r.Email)
        .Produces<AuthSessionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // POST /api/auth/refresh: Làm mới Access Token bằng Refresh Token
        group.MapPost("/refresh", async (
            HttpContext context,
            [FromBody] RefreshAuthRequest request,
            IRefreshAuth refreshAuth,
            CancellationToken ct) =>
        {
            string? session = null;
            if (BrowserSession.Requested(context))
            {
                var secret = BrowserSession.Read(context, request.RefreshToken, true, out session);
                if (secret is null) return Results.Unauthorized();
                request = new RefreshAuthRequest(secret);
            }
            request = request with
            {
                IpAddress = context.Connection.RemoteIpAddress?.ToString(),
                DeviceInfo = context.Request.Headers.UserAgent.ToString()
            };
            var result = await refreshAuth.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.Json(new { error = result.Errors.FirstOrDefault() ?? "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(BrowserSession.Issue(context, new AuthSessionResponse(result.Token!, result.RefreshToken, result.User!,
                RequiresEmailVerification: false, RequiresMfa: false), session));
        })
        .WithName("RefreshToken")
        .RequireRateLimiting(AuthRateLimiting.RefreshPolicy)
        .Produces<AuthSessionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // POST /api/auth/revoke: Thu hồi Refresh Token (Đăng xuất)
        group.MapPost("/revoke", async (
            HttpContext context,
            [FromBody] RevokeTokenRequest request,
            IRevokeToken revokeToken,
            IAccessTokenRevocationStore accessTokens,
            CancellationToken ct) =>
        {
            var browserMarker = BrowserSession.Requested(context) ? request.RefreshToken : null;
            await RevokeCurrentAccessTokenAsync(context, accessTokens, ct, browserMarker);
            if (BrowserSession.Requested(context))
            {
                var secret = BrowserSession.Read(context, request.RefreshToken, true, out var session);
                if (secret is null) return Results.NoContent();
                BrowserSession.Clear(context, session!);
                request = new RevokeTokenRequest(secret);
            }
            await revokeToken.ExecuteAsync(request, ct);
            await RevokeCurrentAccessTokenAsync(context, accessTokens, ct, browserMarker);
            return Results.NoContent();
        })
        .WithName("RevokeToken")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();
    }

    private static async Task RevokeCurrentAccessTokenAsync(
        HttpContext context,
        IAccessTokenRevocationStore accessTokens,
        CancellationToken cancellationToken,
        string? browserMarker)
    {
        var principal = context.User;
        if (string.IsNullOrWhiteSpace(principal.FindFirstValue(JwtRegisteredClaimNames.Jti)))
        {
            string? token = null;
            var authorization = context.Request.Headers.Authorization.ToString();
            if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                var supplied = authorization[7..];
                token = supplied.StartsWith("web-", StringComparison.Ordinal)
                    ? BrowserSession.Read(context, supplied, false, out _)
                    : supplied;
            }
            if (token is null && browserMarker is not null &&
                BrowserSession.Read(context, browserMarker, true, out var browserSession) is not null &&
                browserSession is not null)
                token = BrowserSession.ReadAccessTokenForSession(context, browserSession);
            if (string.IsNullOrWhiteSpace(token)) return;

            var options = context.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
                .Get(JwtBearerDefaults.AuthenticationScheme);
            try
            {
                principal = new JwtSecurityTokenHandler().ValidateToken(token, options.TokenValidationParameters, out _);
            }
            catch (SecurityTokenException) { return; }
            catch (ArgumentException) { return; }
        }

        var jti = principal.FindFirstValue(JwtRegisteredClaimNames.Jti);
        var expiration = principal.FindFirstValue(JwtRegisteredClaimNames.Exp) ??
                         principal.FindFirstValue(ClaimTypes.Expiration);
        if (string.IsNullOrWhiteSpace(jti) ||
            !long.TryParse(expiration, NumberStyles.None, CultureInfo.InvariantCulture, out var expirationSeconds) ||
            expirationSeconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() ||
            expirationSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return;

        await accessTokens.RevokeAsync(jti, DateTimeOffset.FromUnixTimeSeconds(expirationSeconds).UtcDateTime, cancellationToken);
    }
}

internal sealed record AuthSessionResponse(
    string? Token,
    string? RefreshToken,
    UserInfo? User,
    bool? RequiresEmailVerification = null,
    bool? RequiresMfa = null,
    string? MfaChallengeToken = null,
    int? MfaChallengeExpiresInSeconds = null);
