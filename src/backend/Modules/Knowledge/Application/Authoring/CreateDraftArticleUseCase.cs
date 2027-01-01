using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public record CreateDraftArticleCommand(
    string Title,
    string Content,
    IReadOnlyList<string>? Tags = null,
    ArticleVisibility Visibility = ArticleVisibility.Public
);

public interface ICreateDraftArticle
{
    Task<ArticleDto> ExecuteAsync(CreateDraftArticleCommand command, CancellationToken cancellationToken = default);
}

internal sealed class CreateDraftArticleUseCase(
    IKnowledgeWriter writer,
    ICurrentUser currentUser,
    IClock clock) : ICreateDraftArticle
{
    public async Task<ArticleDto> ExecuteAsync(CreateDraftArticleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!KnowledgePermissions.IsStaff(currentUser))
        {
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới có thể tạo bài viết nháp.");
        }

        var authorId = AuthenticatedActor.RequireId(currentUser);
        var article = Article.CreateDraft(authorId, command.Title, command.Content, command.Tags, clock.UtcNow.UtcDateTime, command.Visibility);
        var created = await writer.CreateDraftAsync(article, cancellationToken);
        var revision = writer.GetRevision(created);
        return ArticleDtoMapper.ToDto(created, revision);
    }
}
