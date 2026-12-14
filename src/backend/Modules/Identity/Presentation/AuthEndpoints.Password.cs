using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Identity.Application.ChangePassword;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.ForgotPassword;
using ServiceDesk.Modules.Identity.Application.ResetPassword;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapPasswordEndpoints(RouteGroupBuilder group)
    {
        // POST /api/auth/change-password: Đổi mật khẩu tài khoản đang đăng nhập
        group.MapPost("/change-password", async (
            [FromBody] ChangePasswordRequest request,
            IChangePassword changePassword,
            CancellationToken ct) =>
        {
            var result = await changePassword.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            return Results.Ok(new { message = "Đổi mật khẩu thành công." });
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("ChangePassword")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .RequireAuthorization();

        // POST /api/auth/forgot-password: Yêu cầu gửi OTP đặt lại mật khẩu
        group.MapPost("/forgot-password", async (
            [FromBody] ForgotPasswordRequest request,
            IForgotPassword forgotPassword,
            CancellationToken ct) =>
        {
            var result = await forgotPassword.ExecuteAsync(request, ct);
            if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });
            return Results.Ok(new { message = "Nếu email tồn tại trong hệ thống, yêu cầu đặt lại mật khẩu đã được tiếp nhận." });
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("ForgotPassword")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<ForgotPasswordRequest>(AuthEmailOperation.ForgotPassword, r => r.Email)
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status429TooManyRequests)
        .Produces(StatusCodes.Status503ServiceUnavailable)
        .AllowAnonymous();

        // POST /api/auth/reset-password: Đặt lại mật khẩu bằng mã OTP
        group.MapPost("/reset-password", async (
            [FromBody] ResetPasswordRequest request,
            IResetPassword resetPassword,
            CancellationToken ct) =>
        {
            var result = await resetPassword.ExecuteAsync(request, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            return Results.Ok(new { message = "Đặt lại mật khẩu thành công." });
        })
        .WithName("ResetPassword")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<ResetPasswordRequest>(AuthEmailOperation.ResetPassword, r => r.Email)
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();
    }
}
