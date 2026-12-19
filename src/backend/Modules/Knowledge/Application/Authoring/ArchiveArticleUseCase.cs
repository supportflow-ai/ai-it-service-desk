using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public record ArchiveArticleCommand(Guid Id, uint? ExpectedRevision = null);

public interface IArchiveArticle
{
    Task<ArticleDto> ExecuteAsync(ArchiveArticleCommand command, CancellationToken cancellationToken = default);
}

internal sealed class ArchiveArticleUseCase(
    IKnowledgeWriter writer,
    ICurrentUser currentUser,
    IClock clock,
    IKnowledgeIndexTrigger? indexTrigger = null) : IArchiveArticle
{
    public async Task<ArticleDto> ExecuteAsync(ArchiveArticleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var callerId = AuthenticatedActor.RequireId(currentUser);

        if (!KnowledgePermissions.IsStaff(currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới có thể lưu trữ bài viết.");
        }

        var article = await writer.GetForUpdateAsync(command.Id, cancellationToken);
        if (article == null)
        {
            throw new KeyNotFoundException("Không tìm thấy bài viết.");
        }

        if (!KnowledgePermissions.CanManage(article, callerId, currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ tác giả hoặc quản trị viên mới có quyền lưu trữ bài viết.");
        }

        if (!command.ExpectedRevision.HasValue || command.ExpectedRevision.Value == 0)
        {
            throw new ArgumentException("Expected revision is required.");
        }

        if (writer.GetRevision(article) != command.ExpectedRevision.Value)
        {
            throw new ConcurrencyConflictException("Phiên bản bài viết đã thay đổi. Vui lòng tải lại.");
        }

        article.Archive(clock.UtcNow.UtcDateTime);

        var updated = await writer.UpdateArticleAsync(article, command.ExpectedRevision, cancellationToken);
        if (indexTrigger is not null)
        {
            try
            {
                await indexTrigger.MarkArchivedAsync(updated.Id, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { /* Best-effort trigger; RAG queries already enforce articles.status = Published. */ }
        }
        return ArticleDtoMapper.ToDto(updated, writer.GetRevision(updated));
    }
}
