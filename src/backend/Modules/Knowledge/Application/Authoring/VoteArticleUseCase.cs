using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Knowledge.Application.Authoring;

public interface IVoteArticle
{
    Task<ArticleVoteSummaryDto?> ExecuteAsync(Guid articleId, bool isHelpful, CancellationToken cancellationToken = default);
}

internal sealed class VoteArticleUseCase(
    IKnowledgeQueries queries,
    IArticleVoteStore votes,
    ICurrentUser currentUser,
    IClock clock) : IVoteArticle
{
    public async Task<ArticleVoteSummaryDto?> ExecuteAsync(Guid articleId, bool isHelpful, CancellationToken cancellationToken = default)
    {
        var actorId = AuthenticatedActor.RequireId(currentUser);
        var isStaff = KnowledgePermissions.IsStaff(currentUser);
        var article = await queries.GetByIdAsync(articleId, KnowledgePermissions.ReadScope(currentUser), cancellationToken);
        if (article is null) return null;
        if (!isStaff && article.Visibility == ArticleVisibility.Internal) return null;
        if (article.Status != ArticleStatus.Published)
        {
            if (!isStaff) return null;
            throw new ArticleStateConflictException("Chỉ có thể bình chọn bài viết đã xuất bản.");
        }

        await votes.UpsertAsync(articleId, actorId, isHelpful, clock.UtcNow.UtcDateTime, cancellationToken);
        return await votes.GetSummaryAsync(articleId, actorId, cancellationToken);
    }
}
