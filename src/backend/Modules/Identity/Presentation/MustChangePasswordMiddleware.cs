using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Presentation;

public static class MustChangePasswordApplicationBuilderExtensions
{
    public static IApplicationBuilder UseMustChangePasswordEnforcement(this IApplicationBuilder app) =>
        app.UseMiddleware<MustChangePasswordMiddleware>();
}

internal sealed class MustChangePasswordMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IUserProfileGateway profiles)
    {
        if (context.User.Identity?.IsAuthenticated != true || IsAllowed(context))
        {
            await next(context);
            return;
        }

        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId) || !await profiles.MustChangePasswordAsync(userId, context.RequestAborted))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Password change required.",
            Type = "about:blank",
            Extensions = { ["code"] = "must_change_password", ["traceId"] = context.TraceIdentifier }
        }, options: null, contentType: "application/problem+json", cancellationToken: context.RequestAborted);
    }

    private static bool IsAllowed(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null) return true;
        var method = context.Request.Method;
        var path = context.Request.Path;
        return path.StartsWithSegments("/health") ||
            (HttpMethods.IsGet(method) && path == "/api") ||
            (HttpMethods.IsGet(method) && path == "/api/auth/me") ||
            (HttpMethods.IsPost(method) && path == "/api/auth/change-password") ||
            (HttpMethods.IsPost(method) && path == "/api/auth/revoke") ||
            (HttpMethods.IsPost(method) && path == "/api/auth/refresh");
    }
}
