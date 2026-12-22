using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public record UnarchiveArticleCommand(Guid Id, uint? ExpectedRevision = null);

public interface IUnarchiveArticle
{
    Task<ArticleDto> ExecuteAsync(UnarchiveArticleCommand command, CancellationToken cancellationToken = default);
}

internal sealed class UnarchiveArticleUseCase(
    IKnowledgeWriter writer,
    ICurrentUser currentUser,
    IClock clock) : IUnarchiveArticle
{
    public async Task<ArticleDto> ExecuteAsync(UnarchiveArticleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var callerId = AuthenticatedActor.RequireId(currentUser);

        if (!KnowledgePermissions.IsStaff(currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới có thể khôi phục bài viết.");
        }

        var article = await writer.GetForUpdateAsync(command.Id, cancellationToken);
        if (article == null)
        {
            throw new KeyNotFoundException("Không tìm thấy bài viết.");
        }

        if (!KnowledgePermissions.CanManage(article, callerId, currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ tác giả hoặc quản trị viên mới có quyền khôi phục bài viết.");
        }

        if (!command.ExpectedRevision.HasValue || command.ExpectedRevision.Value == 0)
        {
            throw new ArgumentException("Expected revision is required.");
        }

        if (writer.GetRevision(article) != command.ExpectedRevision.Value)
        {
            throw new ConcurrencyConflictException("Phiên bản bài viết đã thay đổi. Vui lòng tải lại.");
        }

        // Chuyển Archived -> Draft nên không trigger RAG index cho tới khi biên tập viên xuất bản lại.
        article.Unarchive(clock.UtcNow.UtcDateTime);

        var updated = await writer.UpdateArticleAsync(article, command.ExpectedRevision, cancellationToken);
        return ArticleDtoMapper.ToDto(updated, writer.GetRevision(updated));
    }
}
