using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Triage;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.AIAssistance.Presentation;

public static class AiTriageEndpoints
{
    public static IEndpointRouteBuilder MapAiTriageEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tickets").WithTags("AI Triage").AddEndpointFilter<ApiErrorFilter>();

        // POST /api/tickets/{id}/ai-analyze: Kích hoạt phân loại AI theo yêu cầu
        group.MapPost("/{id:guid}/ai-analyze", async (
            Guid id,
            HttpContext httpContext,
            [FromServices] IRequestAiTriage requestAiTriage,
            CancellationToken ct) =>
        {
            var profileValue = httpContext.Request.Headers["X-SupportFlow-Classifier"].ToString();
            AiClassifierProfile? classifierProfile = null;
            if (!string.IsNullOrWhiteSpace(profileValue))
            {
                if (!Enum.TryParse<AiClassifierProfile>(profileValue, true, out var parsed) || !Enum.IsDefined(parsed))
                    return Results.BadRequest(new { code = "invalid_classifier_profile" });
                classifierProfile = parsed;
            }
            var result = await requestAiTriage.ExecuteAsync(id, classifierProfile, ct);
            return Results.Ok(result);
        })
        .WithName("TriggerTicketAiAnalysis")
        .RequireAuthorization("RequireAgent")
        .Produces<AgentTriageView>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        // GET /api/tickets/{id}/triage: Lấy kết quả gợi ý AI Triage (phân quyền xem theo Requester / Agent)
        group.MapGet("/{id:guid}/triage", async (
            Guid id,
            [FromServices] IGetTicketTriage getTicketTriage,
            CancellationToken ct) =>
        {
            var result = await getTicketTriage.ExecuteAsync(id, ct);
            return result.StaffView is not null ? Results.Ok(result.StaffView) : Results.Ok(result.RequesterView);
        })
        .WithName("GetTicketAiTriage")
        .RequireAuthorization()
        .Produces<AgentTriageView>(StatusCodes.Status200OK)
        .Produces<RequesterTriageView>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // POST /api/tickets/{id}/triage/decision: Phê duyệt gợi ý AI (Accept, Override, Reject - HITL)
        group.MapPost("/{id:guid}/triage/decision", async (
            Guid id,
            [FromBody] TriageDecisionRequest request,
            [FromServices] IDecideAiTriage decideAiTriage,
            CancellationToken ct) =>
        {
            var command = new TriageDecisionCommand(
                id,
                request.Decision,
                request.Impact,
                request.Urgency,
                request.CategoryId,
                request.Reason,
                request.ExpectedRevision,
                request.AnalysisId);

            var decisionResult = await decideAiTriage.ExecuteAsync(command, ct);
            return Results.Ok(decisionResult);
        })
        .WithName("DecideTicketAiTriage")
        .RequireAuthorization("RequireAgent")
        .Produces<TriageDecisionResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        // POST /api/ai/classify-draft: Gợi ý phân loại danh mục nháp cho Requester khi đang tạo phiếu (stateless)
        app.MapPost("/api/ai/classify-draft", async (
            [FromBody] ClassifyDraftRequest request,
            HttpContext httpContext,
            [FromServices] IClassifyDraft classifyDraft,
            CancellationToken ct) =>
        {
            var profileValue = httpContext.Request.Headers["X-SupportFlow-Classifier"].ToString();
            AiClassifierProfile? classifierProfile = null;
            if (!string.IsNullOrWhiteSpace(profileValue))
            {
                if (!Enum.TryParse<AiClassifierProfile>(profileValue, true, out var parsed) || !Enum.IsDefined(parsed))
                    return Results.BadRequest(new { code = "invalid_classifier_profile" });
                classifierProfile = parsed;
            }
            var result = await classifyDraft.ExecuteAsync(
                new(request.Title, request.Description, classifierProfile), ct);
            return Results.Ok(result);
        })
        .WithTags("AI Triage")
        .AddEndpointFilter<ApiErrorFilter>()
        .WithName("ClassifyDraftTicket")
        .RequireAuthorization("RequireRequester")
        .Produces<RequesterTriageView>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized);

        // GET /api/tickets/{id}/rag-suggestions: Gợi ý hướng xử lý kèm trích dẫn từ Kho tri thức (RAG)
        group.MapGet("/{id:guid}/rag-suggestions", async (
            Guid id,
            [FromServices] Application.Rag.IGetTicketRagSuggestions getRag,
            CancellationToken ct) =>
        {
            try
            {
                var result = await getRag.ExecuteAsync(id, ct);
                return Results.Ok(result);
            }
            catch (Application.Ports.RagUpstreamException exception)
            {
                var status = exception.Outcome == "Timeout"
                    ? StatusCodes.Status504GatewayTimeout
                    : StatusCodes.Status503ServiceUnavailable;
                return Results.Problem(statusCode: status, extensions: new Dictionary<string, object?>
                {
                    ["code"] = exception.Message
                });
            }
        })
        .WithName("GetTicketRagSuggestions")
        .WithDescription("Runtime dùng pgvector RAG khi KnowledgeIndex/Ai được bật và có đủ bằng chứng; nếu tắt hoặc thiếu bằng chứng, trả NoEvidence với answer null và citations rỗng.")
        .RequireAuthorization("RequireAgent")
        .Produces<RagSuggestionView>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}

public record ClassifyDraftRequest(string Title, string Description);

public record TriageDecisionRequest(
    TriageDecisionType Decision,
    Impact? Impact = null,
    Urgency? Urgency = null,
    string? CategoryId = null,
    string? Reason = null,
    uint? ExpectedRevision = null,
    Guid? AnalysisId = null
);
