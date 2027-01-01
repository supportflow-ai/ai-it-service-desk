using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Knowledge.Application.Contracts;

namespace ServiceDesk.Modules.AIAssistance.Application.Ports;

public sealed record PreparedKnowledgeChunk(
    string ChunkKey,
    int Index,
    string? Section,
    string Content,
    string TextHash,
    int TokenCount,
    float[] Embedding);

public sealed record PreparedKnowledgeIndex(
    Guid ArticleId,
    Guid ArticleVersionId,
    int VersionNumber,
    string SourceHash,
    string ProfileId,
    string ProfileHash,
    IReadOnlyList<PreparedKnowledgeChunk> Chunks);

public sealed record KnowledgeIndexPrepareResult(
    bool Succeeded,
    bool Retryable,
    string? FailureCode,
    PreparedKnowledgeIndex? Index)
{
    public static KnowledgeIndexPrepareResult Success(PreparedKnowledgeIndex index) =>
        new(true, false, null, index);

    public static KnowledgeIndexPrepareResult Failure(bool retryable, string failureCode) =>
        new(false, retryable, failureCode, null);
}

public sealed record RetrievedKnowledgeChunk(
    Guid ArticleId,
    string Title,
    string? Section,
    string Snippet,
    double Score,
    int Version,
    DateTime PublishedAt);

public interface IKnowledgeIndexClient
{
    bool IsEnabled { get; }
    string ProfileId { get; }
    string? ProfileHash { get; }
    Task<KnowledgeIndexPrepareResult> PrepareAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string sourceHash,
        CancellationToken cancellationToken = default);
}

public interface IKnowledgeIndexStore
{
    Task<int> EnqueueMissingPublishedAsync(
        string profileId,
        int limit,
        CancellationToken cancellationToken = default,
        string? profileHash = null);

    Task EnqueueIfMissingAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string profileId,
        string sourceHash,
        CancellationToken cancellationToken = default,
        string? profileHash = null);

    Task<KnowledgeIndexJob?> ClaimNextAsync(
        DateTime now,
        CancellationToken cancellationToken = default);

    Task CompleteWithChunksAsync(
        KnowledgeIndexJob job,
        PreparedKnowledgeIndex prepared,
        DateTime publishedAt,
        DateTime now,
        CancellationToken cancellationToken = default);

    Task MarkSupersededAsync(
        KnowledgeIndexJob job,
        DateTime now,
        CancellationToken cancellationToken = default);

    Task FailAsync(
        KnowledgeIndexJob job,
        DateTime now,
        bool retryable,
        string failureCode,
        CancellationToken cancellationToken = default);

    Task DeactivateArticleAsync(
        Guid articleId,
        DateTime now,
        CancellationToken cancellationToken = default);
}

public interface IKnowledgeVectorSearch
{
    Task<IReadOnlyList<RetrievedKnowledgeChunk>> SearchPublishedAsync(
        float[] queryVector,
        string profileId,
        int topK,
        double minScore,
        CancellationToken cancellationToken = default,
        string? profileHash = null);
}

public interface IRagSynthesizer
{
    Task<RagSuggestionView> SynthesizeAsync(
        string ticketTitle,
        string ticketDescription,
        IReadOnlyList<RetrievedKnowledgeChunk> retrievedChunks,
        CancellationToken cancellationToken = default);
}
