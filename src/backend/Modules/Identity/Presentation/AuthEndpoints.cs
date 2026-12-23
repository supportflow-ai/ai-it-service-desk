using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ServiceDesk.Modules.Identity.Presentation;

/// <summary>Request body cập nhật thông tin người dùng đang đăng nhập.</summary>
public record UpdateCurrentUserProfileRequest(string? FullName, string? PhoneNumber, string? AvatarUrl = null, bool ClearAvatar = false);

/// <summary>
/// Định nghĩa các API endpoints cho phân hệ định danh &amp; xác thực người dùng (Identity &amp; Authentication).
/// </summary>
public static partial class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        // Thứ tự đăng ký giữ nguyên để tài liệu OpenAPI không đổi.
        MapSessionEndpoints(group);
        MapPasswordEndpoints(group);
        MapUserEndpoints(group, app);
        MapSecurityEndpoints(group);
        MapAdminSecurityAuditEndpoint(app);

        return app;
    }
}
