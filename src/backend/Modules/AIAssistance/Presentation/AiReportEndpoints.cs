using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Reports;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.AIAssistance.Presentation;

public static class AiReportEndpoints
{
    public static IEndpointRouteBuilder MapAiReportEndpoints(this IEndpointRouteBuilder app)
    {
        // GET /api/reports/ai-performance: Báo cáo đo lường chất lượng AI Triage (Accept/Override/Reject theo band)
        app.MapGet("/api/reports/ai-performance", async (
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromServices] IGetAiPerformanceReport getAiReport,
            CancellationToken ct) =>
        {
            var report = await getAiReport.ExecuteAsync(new(from, to), ct);
            return Results.Ok(report);
        })
        .WithTags("Reports")
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("GetAiPerformanceReport")
        .RequireAuthorization(PolicyNames.RequireAgent)
        .Produces<AiPerformanceReportDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        return app;
    }
}
