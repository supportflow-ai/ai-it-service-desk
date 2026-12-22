using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public record RepublishArticleCommand(
    Guid Id,
    string Title,
    string Content,
    IReadOnlyList<string>? Tags = null,
    uint? ExpectedRevision = null,
    ArticleVisibility? Visibility = null
);

public interface IRepublishArticle
{
    Task<ArticleDto> ExecuteAsync(RepublishArticleCommand command, CancellationToken cancellationToken = default);
}

internal sealed class RepublishArticleUseCase(
    IKnowledgeWriter writer,
    ICurrentUser currentUser,
    IClock clock,
    IKnowledgeIndexTrigger? indexTrigger = null) : IRepublishArticle
{
    public async Task<ArticleDto> ExecuteAsync(RepublishArticleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var callerId = AuthenticatedActor.RequireId(currentUser);

        if (!KnowledgePermissions.IsStaff(currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới có thể tái xuất bản bài viết.");
        }

        var article = await writer.GetForUpdateAsync(command.Id, cancellationToken);
        if (article == null)
        {
            throw new KeyNotFoundException("Không tìm thấy bài viết.");
        }

        if (!KnowledgePermissions.CanManage(article, callerId, currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ tác giả hoặc quản trị viên mới có quyền tái xuất bản bài viết.");
        }

        if (!command.ExpectedRevision.HasValue || command.ExpectedRevision.Value == 0)
        {
            throw new ArgumentException("Expected revision is required.");
        }

        if (writer.GetRevision(article) != command.ExpectedRevision.Value)
        {
            throw new ConcurrencyConflictException("Phiên bản bài viết đã thay đổi. Vui lòng tải lại.");
        }

        var publisherId = AuthenticatedActor.RequireId(currentUser);
        article.Republish(command.Title, command.Content, command.Tags, publisherId, clock.UtcNow.UtcDateTime, command.Visibility);

        var updated = await writer.UpdateArticleAsync(article, command.ExpectedRevision, cancellationToken);
        if (indexTrigger is not null)
        {
            var latest = updated.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
            if (latest is not null)
            {
                try
                {
                    await indexTrigger.EnqueuePublishedVersionAsync(
                        new KnowledgeArticleIndexSnapshotDto(
                            updated.Id, latest.Id, latest.VersionNumber, latest.Title, latest.Content, latest.PublishedAt),
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception) { /* Best-effort trigger; Worker reconciliation enqueues missed published versions. */ }
            }
        }
        var revision = writer.GetRevision(updated);
        return ArticleDtoMapper.ToDto(updated, revision);
    }
}
