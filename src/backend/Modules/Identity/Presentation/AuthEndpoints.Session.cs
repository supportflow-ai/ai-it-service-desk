using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Auth;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapSessionEndpoints(RouteGroupBuilder group)
    {
        // POST /api/auth/register: Đăng ký tài khoản người dùng mới (mặc định gán vai trò Requester)
        group.MapPost("/register", async (
            [FromBody] RegisterRequest request,
            IRegisterUser registerUser,
            CancellationToken ct) =>
        {
            var result = await registerUser.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            return Results.Created("/api/auth/me", new AuthSessionResponse(result.Token!, result.RefreshToken, result.User!));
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
            [FromBody] LoginRequest request,
            ILoginUser loginUser,
            CancellationToken ct) =>
        {
            var result = await loginUser.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(new AuthSessionResponse(result.Token!, result.RefreshToken, result.User!));
        })
        .WithName("Login")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<LoginRequest>(AuthEmailOperation.Login, r => r.Email)
        .Produces<AuthSessionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // POST /api/auth/refresh: Làm mới Access Token bằng Refresh Token
        group.MapPost("/refresh", async (
            [FromBody] RefreshAuthRequest request,
            IRefreshAuth refreshAuth,
            CancellationToken ct) =>
        {
            var result = await refreshAuth.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.Json(new { error = result.Errors.FirstOrDefault() ?? "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(new AuthSessionResponse(result.Token!, result.RefreshToken, result.User!));
        })
        .WithName("RefreshToken")
        .RequireRateLimiting(AuthRateLimiting.RefreshPolicy)
        .Produces<AuthSessionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        // POST /api/auth/revoke: Thu hồi Refresh Token (Đăng xuất)
        group.MapPost("/revoke", async (
            [FromBody] RevokeTokenRequest request,
            IRevokeToken revokeToken,
            CancellationToken ct) =>
        {
            await revokeToken.ExecuteAsync(request, ct);
            return Results.NoContent();
        })
        .WithName("RevokeToken")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();
    }
}

internal sealed record AuthSessionResponse(
    [property: Required] string Token,
    string? RefreshToken,
    [property: Required] UserInfo User);
