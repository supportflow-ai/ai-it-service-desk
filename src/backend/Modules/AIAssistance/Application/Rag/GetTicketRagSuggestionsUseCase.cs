using System.Text;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.AIAssistance.Application.Rag;

public interface IGetTicketRagSuggestions
{
    Task<RagSuggestionView> ExecuteAsync(Guid ticketId, CancellationToken cancellationToken = default);
}

internal sealed class GetTicketRagSuggestionsUseCase(
    ITicketTriageBridge ticketBridge,
    IEmbeddingService embeddingService,
    IKnowledgeVectorSearch vectorSearch,
    IRagSynthesizer ragSynthesizer,
    IKnowledgeIndexClient indexClient,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<GetTicketRagSuggestionsUseCase>? logger = null) : IGetTicketRagSuggestions
{
    private const int TopK = 5;
    private const double MinEvidenceScore = 0.35;
    private const int MaxQueryCharacters = 900;

    public async Task<RagSuggestionView> ExecuteAsync(Guid ticketId, CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Agent) && !currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới được xem gợi ý RAG.");

        var snapshot = await ticketBridge.GetSnapshotAsync(ticketId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy vé hỗ trợ có mã {ticketId}.");
        if (!snapshot.CanTriage)
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập gợi ý RAG cho vé hỗ trợ này.");

        var generatedAt = clock.UtcNow.UtcDateTime;
        if (!indexClient.IsEnabled)
            return NoEvidence(generatedAt);

        try
        {
            var rawQuery = $"{snapshot.Title}\n\n{snapshot.Description}".Normalize(NormalizationForm.FormKC);
            var queryText = rawQuery.Length <= MaxQueryCharacters ? rawQuery : rawQuery[..MaxQueryCharacters];
            if (queryText.Length != rawQuery.Length)
                logger?.LogInformation("RAG embedding query was truncated to {QueryCharacterLimit} characters.", MaxQueryCharacters);
            var queryVector = await embeddingService.GenerateEmbeddingAsync(queryText, cancellationToken);
            if (queryVector.Length == 0)
                return NoEvidence(generatedAt);

            var retrieved = await vectorSearch.SearchPublishedAsync(
                queryVector,
                indexClient.ProfileId,
                TopK,
                MinEvidenceScore,
                cancellationToken,
                indexClient.ProfileHash);
            if (retrieved.Count == 0)
                return NoEvidence(generatedAt);

            var synthesized = await ragSynthesizer.SynthesizeAsync(
                snapshot.Title,
                snapshot.Description,
                retrieved,
                cancellationToken);
            return synthesized with { GeneratedAt = generatedAt };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RagUpstreamException exception)
        {
            logger?.LogWarning("RAG upstream request failed with {Outcome} ({FailureCode}).", exception.Outcome, exception.Message);
            throw new RagUpstreamException(exception.Outcome == "Timeout" ? "Timeout" : "Unavailable",
                exception.Outcome == "Timeout" ? "ai_timeout" : "ai_unavailable");
        }
        catch (Exception exception)
        {
            logger?.LogWarning("RAG request failed with {FailureType}.", exception.GetType().Name);
            throw new RagUpstreamException("Unavailable", "ai_unavailable");
        }
    }

    private static RagSuggestionView NoEvidence(DateTime generatedAt) => new(
        Outcome: "NoEvidence",
        Answer: null,
        Citations: [],
        Model: null,
        Confidence: null,
        Score: null,
        GeneratedAt: generatedAt);

}
