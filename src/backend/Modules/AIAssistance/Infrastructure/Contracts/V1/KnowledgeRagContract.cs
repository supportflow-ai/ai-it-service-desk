using System.Text.Json;
using System.Text.Json.Serialization;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Knowledge.Application.Contracts;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure.Contracts.V1;

internal sealed record PrepareKnowledgeIndexRequest(
    Guid RequestId,
    Guid ArticleId,
    Guid ArticleVersionId,
    int VersionNumber,
    string SourceHash,
    string ProfileId,
    string Title,
    string Content);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record PrepareKnowledgeIndexChunkWire(
    string ChunkId,
    int Index,
    string Text,
    string TextHash,
    IReadOnlyList<string>? HeadingPath,
    int TokenCount,
    float[] Embedding);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record PrepareKnowledgeIndexResponse(
    Guid RequestId,
    Guid ArticleId,
    Guid ArticleVersionId,
    int VersionNumber,
    string SourceHash,
    string ProfileId,
    string ProfileHash,
    IReadOnlyList<PrepareKnowledgeIndexChunkWire> Chunks);

internal sealed record EmbeddingQueryRequest(Guid RequestId, string Text, string ProfileId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record EmbeddingQueryResponse(
    Guid RequestId,
    string ProfileId,
    string Model,
    int Dimensions,
    float[] Vector);

internal sealed record RagRetrievedChunkWire(
    Guid ArticleId,
    string Title,
    string? Section,
    string Snippet,
    double Score,
    int? Version,
    string? PublishedAt);

internal sealed record RagSynthesizeRequest(
    Guid RequestId,
    string TicketTitle,
    string TicketDescription,
    IReadOnlyList<RagRetrievedChunkWire> RetrievedChunks);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record RagCitationWire(
    Guid ArticleId,
    string Title,
    string? Section,
    string Snippet,
    double? Score,
    int? Version,
    string? PublishedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record RagSynthesizeResponse(
    Guid RequestId,
    string Outcome,
    string? Answer,
    IReadOnlyList<RagCitationWire>? Citations,
    string? Model,
    string? Confidence,
    double? Score);

internal static class KnowledgeRagContractMapper
{
    private const int MaxSectionLength = 300;
    private const int MaxTitleLength = 300;
    private const int MaxSnippetLength = 4000;
    private const int MaxQueryTextLength = 16_384;
    private const int MaxTicketTitleLength = 300;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = false
    };

    public static PrepareKnowledgeIndexRequest ToPrepareRequest(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string sourceHash,
        string profileId,
        Guid requestId) =>
        new(requestId, snapshot.ArticleId, snapshot.ArticleVersionId, snapshot.VersionNumber,
            sourceHash, profileId, snapshot.Title, snapshot.Content);

    public static EmbeddingQueryRequest ToEmbeddingQueryRequest(string text, string profileId, Guid requestId)
    {
        var trimmed = text.Trim();
        if (trimmed.Length > MaxQueryTextLength) trimmed = trimmed[..MaxQueryTextLength];
        return new(requestId, trimmed, profileId);
    }

    public static RagSynthesizeRequest ToSynthesizeRequest(
        string ticketTitle,
        string ticketDescription,
        IReadOnlyList<RetrievedKnowledgeChunk> chunks,
        Guid requestId)
    {
        var safeTitle = Truncate(ticketTitle.Trim(), MaxTicketTitleLength);
        var safeDescription = Truncate(ticketDescription.Trim(), MaxQueryTextLength);
        var wireChunks = chunks
            .Take(10)
            .Select(c => new RagRetrievedChunkWire(
                c.ArticleId,
                Truncate(c.Title.Trim(), MaxTitleLength),
                string.IsNullOrWhiteSpace(c.Section) ? null : Truncate(c.Section.Trim(), MaxSectionLength),
                Truncate(c.Snippet.Trim(), MaxSnippetLength),
                Math.Clamp(c.Score, 0.0, 1.0),
                c.Version > 0 ? c.Version : null,
                DateTime.SpecifyKind(c.PublishedAt, DateTimeKind.Utc).ToString("O")))
            .ToArray();
        return new(requestId, safeTitle, safeDescription, wireChunks);
    }

    public static PreparedKnowledgeIndex? ParsePrepareResponse(PrepareKnowledgeIndexRequest request, string json)
    {
        try
        {
            var response = JsonSerializer.Deserialize<PrepareKnowledgeIndexResponse>(json, JsonOptions);
            if (response is null ||
                response.RequestId != request.RequestId ||
                response.ArticleId != request.ArticleId ||
                response.ArticleVersionId != request.ArticleVersionId ||
                response.VersionNumber != request.VersionNumber ||
                !string.Equals(response.SourceHash, request.SourceHash, StringComparison.Ordinal) ||
                !string.Equals(response.ProfileId, request.ProfileId, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(response.ProfileHash) ||
                response.ProfileHash.Length != 64 ||
                response.Chunks is null || response.Chunks.Count == 0)
            {
                return null;
            }

            var chunks = new List<PreparedKnowledgeChunk>(response.Chunks.Count);
            var seenIndexes = new HashSet<int>();
            foreach (var chunk in response.Chunks)
            {
                if (chunk is null ||
                    string.IsNullOrWhiteSpace(chunk.ChunkId) || chunk.ChunkId.Length != 64 ||
                    string.IsNullOrWhiteSpace(chunk.Text) ||
                    string.IsNullOrWhiteSpace(chunk.TextHash) || chunk.TextHash.Length != 64 ||
                    chunk.Index < 0 || !seenIndexes.Add(chunk.Index) ||
                    chunk.TokenCount < 0 ||
                    !IsValidNormalizedVector(chunk.Embedding))
                {
                    return null;
                }

                var section = chunk.HeadingPath is { Count: > 0 }
                    ? Truncate(string.Join(" > ", chunk.HeadingPath.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim())), MaxSectionLength)
                    : null;
                if (string.IsNullOrWhiteSpace(section)) section = null;

                chunks.Add(new PreparedKnowledgeChunk(
                    chunk.ChunkId, chunk.Index, section, chunk.Text, chunk.TextHash, chunk.TokenCount, chunk.Embedding));
            }

            return new PreparedKnowledgeIndex(
                response.ArticleId,
                response.ArticleVersionId,
                response.VersionNumber,
                response.SourceHash,
                response.ProfileId,
                response.ProfileHash,
                chunks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static float[]? ParseEmbeddingQueryResponse(EmbeddingQueryRequest request, string json)
    {
        try
        {
            var response = JsonSerializer.Deserialize<EmbeddingQueryResponse>(json, JsonOptions);
            if (response is null ||
                response.RequestId != request.RequestId ||
                !string.Equals(response.ProfileId, request.ProfileId, StringComparison.Ordinal) ||
                response.Dimensions != KnowledgeIndexJob.VectorDimensions ||
                !IsValidNormalizedVector(response.Vector))
            {
                return null;
            }

            return response.Vector;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static RagSuggestionView? ParseSynthesizeResponse(
        RagSynthesizeRequest request,
        string json,
        DateTime generatedAt)
    {
        try
        {
            var response = JsonSerializer.Deserialize<RagSynthesizeResponse>(json, JsonOptions);
            if (response is null || response.RequestId != request.RequestId)
                return null;

            var outcome = response.Outcome switch
            {
                "Answered" => "Answered",
                "NoEvidence" => "NoEvidence",
                _ => null
            };
            if (outcome is null) return null;

            if (response.Score.HasValue && !ConfidencePolicy.IsValidScore(response.Score.Value))
                return null;

            var allowedIds = request.RetrievedChunks.Select(c => c.ArticleId).ToHashSet();
            var citations = (response.Citations ?? [])
                .Where(c => c is not null
                    && allowedIds.Contains(c.ArticleId)
                    && !string.IsNullOrWhiteSpace(c.Title)
                    && !string.IsNullOrWhiteSpace(c.Snippet)
                    && (!c.Score.HasValue || ConfidencePolicy.IsValidScore(c.Score.Value)))
                .Select(c => new RagCitationDto(
                    c.ArticleId,
                    c.Title,
                    c.Section,
                    c.Snippet,
                    c.Score,
                    c.Version,
                    DateTime.TryParse(c.PublishedAt, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                        out var parsed)
                        ? parsed
                        : null))
                .ToArray();

            if (outcome == "Answered" && citations.Length == 0)
                return null;

            ConfidenceBand? confidence = response.Confidence switch
            {
                "High" => ConfidenceBand.High,
                "Medium" => ConfidenceBand.Medium,
                "Low" => ConfidenceBand.Low,
                null or "" => null,
                _ => null
            };

            return new RagSuggestionView(
                Outcome: outcome,
                Answer: outcome == "Answered" ? response.Answer : null,
                Citations: outcome == "Answered" ? citations : [],
                Model: response.Model,
                Confidence: outcome == "Answered" ? confidence : null,
                Score: outcome == "Answered" ? response.Score : null,
                GeneratedAt: generatedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsValidNormalizedVector(float[]? vector)
    {
        if (vector is null || vector.Length != KnowledgeIndexJob.VectorDimensions) return false;
        double sumSquares = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            var value = vector[i];
            if (!float.IsFinite(value)) return false;
            sumSquares += (double)value * value;
        }
        var norm = Math.Sqrt(sumSquares);
        return norm is >= 0.99 and <= 1.01;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
