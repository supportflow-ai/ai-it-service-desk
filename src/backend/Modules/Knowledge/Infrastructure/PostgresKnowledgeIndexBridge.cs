using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Domain;

namespace ServiceDesk.Modules.Knowledge.Infrastructure;

internal sealed class PostgresKnowledgeIndexBridge(DbContext context) : IKnowledgeIndexBridge
{
    public async Task<KnowledgeArticleIndexSnapshotDto?> GetPublishedVersionAsync(
        Guid articleId,
        Guid articleVersionId,
        CancellationToken cancellationToken = default)
    {
        return await context.Set<Article>().AsNoTracking()
            .Where(a => a.Id == articleId && a.Status == ArticleStatus.Published)
            .Join(
                context.Set<ArticleVersion>().AsNoTracking()
                    .Where(v => v.Id == articleVersionId && v.ArticleId == articleId),
                a => new { ArticleId = a.Id, VersionNumber = a.Version },
                v => new { v.ArticleId, v.VersionNumber },
                (_, v) => new KnowledgeArticleIndexSnapshotDto(
                    v.ArticleId,
                    v.Id,
                    v.VersionNumber,
                    v.Title,
                    v.Content,
                    v.PublishedAt))
            .FirstOrDefaultAsync(cancellationToken);
    }
}

internal sealed class NoOpKnowledgeIndexTrigger : IKnowledgeIndexTrigger
{
    public Task EnqueuePublishedVersionAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task MarkArchivedAsync(
        Guid articleId,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
