using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.SharedKernel.Web;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Modules.Identity.Infrastructure.Security;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapSecurityEndpoints(RouteGroupBuilder group)
    {
        group.MapPost("/login/mfa", async (HttpContext context, [FromBody] MfaLoginRequest request,
            ILoginWithMfa login, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await login.ExecuteAsync(request, context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString(), ct);
            if (!result.Succeeded || result.Token is null || result.User is null)
                return Results.Json(new { error = result.Errors.FirstOrDefault() ?? "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
            var response = new AuthSessionResponse(result.Token, result.RefreshToken, result.User,
                RequiresEmailVerification: false, RequiresMfa: false);
            return Results.Ok(BrowserSession.Issue(context, response, force: result.IsBrowserSession));
        })
        .WithName("LoginWithMfa")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces<AuthSessionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        group.MapPost("/mfa/setup", async (HttpContext context, ISetupMfa setup, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await setup.ExecuteAsync(ct);
            return result is null ? Results.Conflict(new { error = "MfaAlreadyEnabled" }) : Results.Ok(result);
        })
            .WithName("SetupMfa")
            .RequireRateLimiting(AuthRateLimiting.IpPolicy)
            .Produces<MfaSetupResponse>(StatusCodes.Status200OK)
            .RequireAuthorization();

        group.MapPost("/mfa/enable", async (HttpContext context, [FromBody] MfaCodeRequest request, IEnableMfa enable, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var codes = await enable.EnableAsync(request.Code, ct);
            return codes is null ? Results.BadRequest(new { error = "InvalidMfaCode" }) : Results.Ok(new RecoveryCodesResponse(codes.ToArray()));
        })
        .WithName("EnableMfa")
        .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireAuthorization();

        group.MapPost("/mfa/disable", async (HttpContext context, [FromBody] MfaDisableRequest request, IDisableMfa disable, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await disable.ExecuteAsync(request, ct);
            return result.Succeeded ? Results.Ok(new IdentityMessageResponse("MFA disabled.")) : Results.BadRequest(new { errors = result.Errors });
        })
        .WithName("DisableMfa")
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireAuthorization();

        group.MapPost("/mfa/recovery-codes/regenerate", async (HttpContext context, [FromBody] MfaCodeRequest request,
            IRegenerateMfaRecoveryCodes regenerate, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var codes = await regenerate.RegenerateAsync(request.Code, ct);
            return codes is null ? Results.BadRequest(new { error = "InvalidMfaCode" }) : Results.Ok(new RecoveryCodesResponse(codes.ToArray()));
        })
        .WithName("RegenerateMfaRecoveryCodes")
        .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireAuthorization();

        group.MapGet("/sessions", async (HttpContext context, IManageSessions sessions, CancellationToken ct) =>
        {
            var refreshToken = CurrentRefreshToken(context);
            return Results.Ok(await sessions.ListAsync(refreshToken, ct, CurrentSessionFamilyId(context)));
        })
            .WithName("ListSessions")
        .Produces<IReadOnlyList<SessionInfo>>(StatusCodes.Status200OK)
            .RequireAuthorization();

        group.MapDelete("/sessions/{sessionId:guid}", async (HttpContext context, Guid sessionId, IManageSessions sessions,
            CancellationToken ct) =>
        {
            var revoked = await sessions.RevokeAsync(sessionId, context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString(), ct);
            return revoked ? Results.NoContent() : Results.NotFound();
        })
        .WithName("RevokeSession")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .RequireAuthorization();

        group.MapPost("/sessions/revoke-others", async (HttpContext context, IManageSessions sessions, CancellationToken ct) =>
        {
            var refreshToken = CurrentRefreshToken(context);
            var count = await sessions.RevokeOthersAsync(refreshToken, context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString(), ct, CurrentSessionFamilyId(context));
            return Results.Ok(new SessionRevokeResponse(count));
        })
        .WithName("RevokeOtherSessions")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces<SessionRevokeResponse>(StatusCodes.Status200OK)
        .RequireAuthorization();

        group.MapGet("/me/security-events", async (IGetOwnSecurityEvents events, CancellationToken ct,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 50, [FromQuery] DateTime? from = null,
            [FromQuery] DateTime? to = null, [FromQuery] string? eventType = null, [FromQuery] string? outcome = null) =>
                Results.Ok(await events.ExecuteAsync(new SecurityAuditQuery(page, pageSize, EventType: eventType, Outcome: outcome, From: from, To: to), ct)))
            .WithName("GetOwnSecurityEvents")
            .AddEndpointFilter<ApiErrorFilter>()
            .Produces<SecurityAuditLogPage>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization();
    }

    private static void MapAdminSecurityAuditEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/admin/security-audit-logs", async (IGetSecurityAuditLogs logs, CancellationToken ct,
            [FromQuery] string? eventType = null, [FromQuery] string? userId = null, [FromQuery] string? outcome = null,
            [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50) =>
                Results.Ok(await logs.ExecuteAsync(new SecurityAuditQuery(page, pageSize, eventType, userId, outcome, from, to), ct)))
            .WithName("GetSecurityAuditLogs")
            .AddEndpointFilter<ApiErrorFilter>()
            .Produces<SecurityAuditLogPage>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(PolicyNames.RequireAdmin);
    }

    private static string? CurrentRefreshToken(HttpContext context)
    {
        var header = context.Request.Headers["X-Refresh-Token"].ToString();
        if (!string.IsNullOrWhiteSpace(header))
            return header.StartsWith("web-", StringComparison.Ordinal) ? BrowserSession.Read(context, header, true, out _) : header;
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer web-", StringComparison.OrdinalIgnoreCase))
        {
            var marker = authorization[7..];
            _ = BrowserSession.Read(context, marker, false, out var sessionId);
            if (sessionId is not null) return context.Request.Cookies["__Host-sd-r-" + sessionId];
        }
        return null;
    }

    private static Guid? CurrentSessionFamilyId(HttpContext context)
    {
        var sidClaims = context.User.FindAll(JwtTokenGenerator.SessionIdClaimType).ToArray();
        if (sidClaims.Length != 1) return null;
        return Guid.TryParseExact(sidClaims[0].Value, "D", out var familyId) && familyId != Guid.Empty ? familyId : null;
    }
}
