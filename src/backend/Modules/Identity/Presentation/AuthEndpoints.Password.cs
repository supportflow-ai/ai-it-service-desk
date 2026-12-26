using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Identity.Application.Passwords;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.SharedKernel.Web;
using ServiceDesk.Modules.Identity.Application.Auth;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapPasswordEndpoints(RouteGroupBuilder group)
    {
        group.MapPost("/verify-email", async (
            [FromBody] VerifyEmailRequest request,
            IVerifyEmail verifyEmail,
            CancellationToken ct) =>
        {
            var verified = await verifyEmail.ExecuteAsync(request, ct);
            return verified ? Results.Ok(new IdentityMessageResponse("Email verified.")) : Results.BadRequest(new { error = "InvalidVerificationCode" });
        })
        .WithName("VerifyEmail")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<VerifyEmailRequest>(AuthEmailOperation.VerifyEmail, r => r.Email)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

        group.MapPost("/resend-verification", async (
            [FromBody] ResendVerificationRequest request,
            IResendEmailVerification resend,
            CancellationToken ct) =>
        {
            await resend.ResendAsync(request.Email, ct);
            return Results.Accepted(value: new IdentityMessageResponse("If the address requires verification, a new code has been sent."));
        })
        .WithName("ResendVerification")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<ResendVerificationRequest>(AuthEmailOperation.ResendVerification, r => r.Email)
        .Produces<IdentityMessageResponse>(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();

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

            return Results.Ok(new IdentityMessageResponse("Đổi mật khẩu thành công."));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("ChangePassword")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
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
            return Results.Ok(new IdentityMessageResponse("Nếu email tồn tại trong hệ thống, yêu cầu đặt lại mật khẩu đã được tiếp nhận."));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("ForgotPassword")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<ForgotPasswordRequest>(AuthEmailOperation.ForgotPassword, r => r.Email)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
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

            return Results.Ok(new IdentityMessageResponse("Đặt lại mật khẩu thành công."));
        })
        .WithName("ResetPassword")
        .RequireRateLimiting(AuthRateLimiting.IpPolicy)
        .RequireEmailRateLimit<ResetPasswordRequest>(AuthEmailOperation.ResetPassword, r => r.Email)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status429TooManyRequests)
        .AllowAnonymous();
    }
}
