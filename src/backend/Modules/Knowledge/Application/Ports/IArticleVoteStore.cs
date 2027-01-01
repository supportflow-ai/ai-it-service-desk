using ServiceDesk.Modules.Knowledge.Application.Contracts;

namespace ServiceDesk.Modules.Knowledge.Application.Ports;

public interface IArticleVoteStore
{
    Task<int> UpsertAsync(Guid articleId, Guid userId, bool isHelpful, DateTime updatedAt, CancellationToken cancellationToken = default);
    Task<int> RemoveAsync(Guid articleId, Guid userId, CancellationToken cancellationToken = default);
    Task<ArticleVoteSummaryDto> GetSummaryAsync(Guid articleId, Guid userId, CancellationToken cancellationToken = default);
}
