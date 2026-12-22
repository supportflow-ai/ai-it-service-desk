using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public record DeleteDraftArticleCommand(Guid Id, uint? ExpectedRevision = null);

public interface IDeleteDraftArticle
{
    Task ExecuteAsync(DeleteDraftArticleCommand command, CancellationToken cancellationToken = default);
}

internal sealed class ArticleStateConflictException : ConflictException
{
    public ArticleStateConflictException(string message) : base(message) { }

    public ArticleStateConflictException(string message, Exception innerException) : base(message, innerException) { }
}

internal sealed class DeleteDraftArticleUseCase(
    IKnowledgeWriter writer,
    ICurrentUser currentUser) : IDeleteDraftArticle
{
    public async Task ExecuteAsync(DeleteDraftArticleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var callerId = AuthenticatedActor.RequireId(currentUser);

        if (!KnowledgePermissions.IsStaff(currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới có thể xóa bài viết nháp.");
        }

        if (command.ExpectedRevision.HasValue && command.ExpectedRevision.Value == 0)
        {
            throw new ArgumentException("Expected revision must be greater than 0.");
        }

        var article = await writer.GetForUpdateAsync(command.Id, cancellationToken);
        if (article == null)
        {
            throw new KeyNotFoundException("Không tìm thấy bài viết.");
        }

        if (!KnowledgePermissions.CanManage(article, callerId, currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ tác giả hoặc quản trị viên mới có quyền xóa bản nháp.");
        }

        if (command.ExpectedRevision.HasValue && writer.GetRevision(article) != command.ExpectedRevision.Value)
        {
            throw new ConcurrencyConflictException("Phiên bản bài viết đã thay đổi. Vui lòng tải lại.");
        }

        try
        {
            article.EnsureCanDeleteDraft();
        }
        catch (InvalidOperationException ex)
        {
            throw new ArticleStateConflictException(ex.Message, ex);
        }

        await writer.DeleteDraftAsync(article, command.ExpectedRevision, cancellationToken);
    }
}
