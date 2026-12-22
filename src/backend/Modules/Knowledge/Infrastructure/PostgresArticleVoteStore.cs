using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;

namespace ServiceDesk.Modules.Knowledge.Infrastructure;

internal sealed class PostgresArticleVoteStore(DbContext context) : IArticleVoteStore
{
    public Task<int> UpsertAsync(Guid articleId, Guid userId, bool isHelpful, DateTime updatedAt, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.article_votes (article_id, user_id, is_helpful, created_at, updated_at)
            VALUES ({articleId}, {userId}, {isHelpful}, {updatedAt}, {updatedAt})
            ON CONFLICT (article_id, user_id) DO UPDATE SET
                is_helpful = EXCLUDED.is_helpful,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);

    public Task<int> RemoveAsync(Guid articleId, Guid userId, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.article_votes WHERE article_id = {articleId} AND user_id = {userId}
            """, cancellationToken);

    public async Task<ArticleVoteSummaryDto> GetSummaryAsync(Guid articleId, Guid userId, CancellationToken cancellationToken = default)
    {
        return await context.Set<ServiceDesk.Modules.Knowledge.Domain.Article>().AsNoTracking()
            .Where(article => article.Id == articleId)
            .Select(article => new ArticleVoteSummaryDto(
                context.Set<ServiceDesk.Modules.Knowledge.Domain.ArticleVote>().Count(vote => vote.ArticleId == article.Id && vote.IsHelpful),
                context.Set<ServiceDesk.Modules.Knowledge.Domain.ArticleVote>().Count(vote => vote.ArticleId == article.Id && !vote.IsHelpful),
                context.Set<ServiceDesk.Modules.Knowledge.Domain.ArticleVote>()
                    .Where(vote => vote.ArticleId == article.Id && vote.UserId == userId)
                    .Select(vote => (bool?)vote.IsHelpful)
                    .FirstOrDefault()))
            .SingleOrDefaultAsync(cancellationToken) ?? new ArticleVoteSummaryDto(0, 0, null);
    }
}
