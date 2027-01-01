using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public interface IRemoveArticleVote
{
    Task<ArticleVoteSummaryDto?> ExecuteAsync(Guid articleId, CancellationToken cancellationToken = default);
}

internal sealed class RemoveArticleVoteUseCase(
    IKnowledgeQueries queries,
    IArticleVoteStore votes,
    ICurrentUser currentUser) : IRemoveArticleVote
{
    public async Task<ArticleVoteSummaryDto?> ExecuteAsync(Guid articleId, CancellationToken cancellationToken = default)
    {
        var actorId = AuthenticatedActor.RequireId(currentUser);
        var isStaff = KnowledgePermissions.IsStaff(currentUser);
        var article = await queries.GetByIdAsync(articleId, KnowledgePermissions.ReadScope(currentUser), cancellationToken);
        if (article is null) return null;
        if (!isStaff && article.Visibility == ArticleVisibility.Internal) return null;
        if (article.Status != ArticleStatus.Published)
        {
            if (!isStaff) return null;
            throw new ArticleStateConflictException("Chỉ có thể xóa bình chọn của bài viết đã xuất bản.");
        }

        await votes.RemoveAsync(articleId, actorId, cancellationToken);
        return await votes.GetSummaryAsync(articleId, actorId, cancellationToken);
    }
}
