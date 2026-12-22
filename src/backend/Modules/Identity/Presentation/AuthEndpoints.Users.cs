using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Identity.Application.Users;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.Identity.Presentation;

public static partial class AuthEndpoints
{
    private static void MapUserEndpoints(RouteGroupBuilder group, IEndpointRouteBuilder app)
    {
        // GET /api/auth/me: Lấy thông tin tài khoản và danh sách vai trò (roles) của người dùng đang đăng nhập
        group.MapGet("/me", async (
            IGetCurrentUser getCurrentUser,
            CancellationToken ct) =>
        {
            var user = await getCurrentUser.ExecuteAsync(ct);
            if (user == null)
            {
                return Results.NotFound();
            }

            return Results.Ok(user);
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("GetCurrentUser")
        .Produces<UserInfo>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .RequireAuthorization();

        // PUT /api/auth/me: Cập nhật thông tin tài khoản người dùng đang đăng nhập (họ tên, số điện thoại)
        group.MapPut("/me", async (
            [FromBody] UpdateCurrentUserProfileRequest request,
            IUpdateCurrentUserProfile updateProfile,
            CancellationToken ct) =>
        {
            var user = await updateProfile.ExecuteAsync(new(request.FullName, request.PhoneNumber, request.AvatarUrl, request.ClearAvatar), ct);
            if (user == null)
            {
                return Results.NotFound();
            }

            return Results.Ok(user);
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("UpdateCurrentUserProfile")
        .RequireAuthorization()
        .Produces<UserInfo>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/me/avatar/upload-url", async (
            [FromBody] AvatarUploadRequest request,
            IManageCurrentUserAvatar avatars,
            CancellationToken ct) => Results.Ok(await avatars.CreateUploadUrlAsync(request, ct)))
            .AddEndpointFilter<ApiErrorFilter>()
            .WithName("CreateCurrentUserAvatarUploadUrl")
            .RequireAuthorization()
            .RequireRateLimiting(AuthRateLimiting.IpPolicy)
            .Produces<AvatarUploadUrlResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/me/avatar/confirm", async (
            [FromBody] AvatarConfirmRequest request,
            IManageCurrentUserAvatar avatars,
            CancellationToken ct) =>
        {
            var user = await avatars.ConfirmAsync(request, ct);
            return user is null ? Results.NotFound() : Results.Ok(user);
        })
            .AddEndpointFilter<ApiErrorFilter>()
            .WithName("ConfirmCurrentUserAvatar")
            .RequireAuthorization()
            .RequireRateLimiting(AuthRateLimiting.IpPolicy)
            .Produces<UserInfo>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/me/avatar", async (
            IManageCurrentUserAvatar avatars,
            CancellationToken ct) =>
        {
            var user = await avatars.DeleteAsync(ct);
            return user is null ? Results.NotFound() : Results.Ok(user);
        })
            .AddEndpointFilter<ApiErrorFilter>()
            .WithName("DeleteCurrentUserAvatar")
            .RequireAuthorization()
            .Produces<UserInfo>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        // GET /api/users: Lấy danh sách người dùng theo vai trò (Agent/Admin)
        app.MapGet("/api/users", async (
            [FromQuery] string? role,
            [FromServices] IGetUsersByRole getUsersByRole,
            CancellationToken ct) =>
        {
            var targetRole = string.IsNullOrWhiteSpace(role) ? RoleNames.Agent : role;
            var users = await getUsersByRole.ExecuteAsync(new(targetRole), ct);
            return Results.Ok(users.Select(user => new UserSummaryResponse(user.UserId, user.FullName)));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("GetUsers")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<IReadOnlyList<UserSummaryResponse>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        app.MapGet("/api/admin/users", async (IListAdminUsers list, CancellationToken ct,
            int page = 1, int pageSize = 20, string? role = null, string? query = null, Guid? departmentId = null) =>
            Results.Ok(await list.ExecuteAsync(page, pageSize, role, ct, query, departmentId)))
            .AddEndpointFilter<ApiErrorFilter>()
            .WithName("ListAdminUsers")
            .RequireAuthorization(PolicyNames.RequireAdmin)
            .Produces<AdminUserPage>()
            .Produces(400).Produces(401).Produces(403);

        app.MapPost("/api/admin/users", async (
            [FromBody] AdminCreateUserRequest request,
            [FromServices] ICreateAdminUser createUser,
            CancellationToken ct) =>
        {
            var user = await createUser.ExecuteAsync(request, ct);
            return Results.Created($"/api/admin/users/{user.UserId}", user);
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("CreateAdminUser")
        .RequireAuthorization(PolicyNames.RequireAdmin)
        .Produces<AdminCreateUserResponse>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        app.MapPut("/api/users/{id:guid}/department", async (
            Guid id,
            [FromBody] UpdateUserDepartmentRequest request,
            [FromServices] IUpdateUserDepartment updateDepartment,
            CancellationToken ct) =>
        {
            await updateDepartment.ExecuteAsync(id, request, ct);
            return Results.NoContent();
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("UpdateUserDepartment")
        .RequireAuthorization(PolicyNames.RequireAdmin)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        // PUT /api/users/{id}/roles: Quản trị viên phân quyền cho người dùng
        app.MapPut("/api/users/{id:guid}/roles", async (
            Guid id,
            [FromBody] AssignRolesRequest request,
            [FromServices] IAssignUserRoles assignRoles,
            CancellationToken ct) =>
        {
            var result = await assignRoles.ExecuteAsync(id, request, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            return Results.Ok(new IdentityMessageResponse("Cập nhật vai trò thành công."));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("AssignUserRoles")
        .Produces(404).Produces(409)
        .RequireAuthorization(PolicyNames.RequireAdmin)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        // PUT /api/users/{id}/status: Quản trị viên vô hiệu hóa hoặc kích hoạt lại tài khoản
        app.MapPut("/api/users/{id:guid}/status", async (
            Guid id,
            [FromBody] UpdateUserStatusRequest request,
            [FromServices] IUpdateUserStatus updateStatus,
            CancellationToken ct) =>
        {
            var result = await updateStatus.ExecuteAsync(id, request, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            var message = request.IsActive ? "Kích hoạt tài khoản thành công." : "Vô hiệu hóa tài khoản thành công.";
            return Results.Ok(new IdentityMessageResponse(message));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("UpdateUserStatus")
        .RequireAuthorization(PolicyNames.RequireAdmin)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        // POST /api/users/{id}/unlock: Quản trị viên mở khóa tài khoản bị khóa tạm do sai mật khẩu
        app.MapPost("/api/users/{id:guid}/unlock", async (
            Guid id,
            [FromServices] IUnlockUser unlockUser,
            CancellationToken ct) =>
        {
            var result = await unlockUser.ExecuteAsync(id, ct);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { errors = result.Errors });
            }

            return Results.Ok(new IdentityMessageResponse("Mở khóa tài khoản thành công."));
        })
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("UnlockUser")
        .RequireAuthorization(PolicyNames.RequireAdmin)
        .Produces<IdentityMessageResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);
    }
}

internal sealed record UserSummaryResponse(
    [property: Required] string UserId,
    string? FullName);
internal sealed record IdentityMessageResponse([property: Required] string Message);
