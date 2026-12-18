using System.ComponentModel.DataAnnotations;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Api.Endpoints;

/// <summary>
/// Các endpoints kiểm tra và chẩn đoán phân quyền hệ thống (Diagnostic).
/// </summary>
public static class DiagnosticEndpoints
{
    public static IEndpointRouteBuilder MapDiagnosticEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/diag").WithTags("Diagnostic");

        // GET /api/diag/protected: Yêu cầu bất kỳ người dùng nào đã đăng nhập
        group.MapGet("/protected", () => TypedResults.Ok(new DiagnosticResponse("Authenticated")))
            .WithName("DiagProtected")
            .RequireAuthorization();

        // GET /api/diag/agent-only: Yêu cầu quyền Agent hoặc Admin
        group.MapGet("/agent-only", () => TypedResults.Ok(new DiagnosticResponse("Agent+ only")))
            .WithName("DiagAgentOnly")
            .RequireAuthorization(PolicyNames.RequireAgent);

        // GET /api/diag/admin-only: Yêu cầu quyền Admin
        group.MapGet("/admin-only", () => TypedResults.Ok(new DiagnosticResponse("Admin only")))
            .WithName("DiagAdminOnly")
            .RequireAuthorization(PolicyNames.RequireAdmin);

        return app;
    }
}

internal sealed record DiagnosticResponse([property: Required] string Message);

internal sealed record ApiInfoResponse(
    [property: Required] string Service,
    [property: Required] string Version,
    [property: Required] string Status);
