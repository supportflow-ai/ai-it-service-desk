namespace ServiceDesk.Modules.Knowledge.Application.Contracts;

public sealed record KnowledgeArticleIndexSnapshotDto(
    Guid ArticleId,
    Guid ArticleVersionId,
    int VersionNumber,
    string Title,
    string Content,
    DateTime PublishedAt);

public interface IKnowledgeIndexBridge
{
    Task<KnowledgeArticleIndexSnapshotDto?> GetPublishedVersionAsync(
        Guid articleId,
        Guid articleVersionId,
        CancellationToken cancellationToken = default);
}

public interface IKnowledgeIndexTrigger
{
    Task EnqueuePublishedVersionAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        CancellationToken cancellationToken = default);

    Task MarkArchivedAsync(
        Guid articleId,
        CancellationToken cancellationToken = default);
}
