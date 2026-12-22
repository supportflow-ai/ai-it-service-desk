using Moq;
using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Knowledge;

public sealed class ArticleVoteUseCaseTests
{
    [Fact]
    public async Task VoteUpsertsAndReturnsUpdatedSummary()
    {
        var articleId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var user = User(userId, requester: true);
        var queries = new Mock<IKnowledgeQueries>();
        var votes = new Mock<IArticleVoteStore>();
        var clock = new Mock<IClock>();
        var summary = new ArticleVoteSummaryDto(4, 1, true);
        queries.Setup(q => q.GetByIdAsync(articleId, It.IsAny<KnowledgeReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ArticleDto(articleId, ArticleStatus.Published, ArticleVisibility.Public));
        votes.Setup(v => v.UpsertAsync(articleId, userId, true, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        votes.Setup(v => v.GetSummaryAsync(articleId, userId, It.IsAny<CancellationToken>())).ReturnsAsync(summary);
        clock.SetupGet(value => value.UtcNow).Returns(DateTimeOffset.UtcNow);

        var result = await new VoteArticleUseCase(queries.Object, votes.Object, user.Object, clock.Object).ExecuteAsync(articleId, true);

        Assert.Equal(summary, result);
        votes.VerifyAll();
    }

    [Theory]
    [InlineData(ArticleStatus.Published)]
    [InlineData(ArticleStatus.Draft)]
    [InlineData(ArticleStatus.Archived)]
    public async Task RequesterCannotVoteUnreadableInternalOrUnpublishedArticle(ArticleStatus status)
    {
        var articleId = Guid.NewGuid();
        var user = User(Guid.NewGuid(), requester: true);
        var queries = new Mock<IKnowledgeQueries>();
        var votes = new Mock<IArticleVoteStore>();
        queries.Setup(q => q.GetByIdAsync(articleId, It.IsAny<KnowledgeReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(status == ArticleStatus.Published
                ? ArticleDto(articleId, status, ArticleVisibility.Internal)
                : null);

        Assert.Null(await new VoteArticleUseCase(queries.Object, votes.Object, user.Object, Mock.Of<IClock>()).ExecuteAsync(articleId, true));
        Assert.Null(await new RemoveArticleVoteUseCase(queries.Object, votes.Object, user.Object).ExecuteAsync(articleId));
        votes.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ArticleStatus.Draft)]
    [InlineData(ArticleStatus.Archived)]
    public async Task StaffCannotVoteOrRemoveVoteOnUnpublishedArticle(ArticleStatus status)
    {
        var articleId = Guid.NewGuid();
        var user = User(Guid.NewGuid(), requester: false, agent: true);
        var queries = new Mock<IKnowledgeQueries>();
        var votes = new Mock<IArticleVoteStore>();
        var article = ArticleDto(articleId, status, ArticleVisibility.Internal);
        queries.Setup(q => q.GetByIdAsync(articleId, It.IsAny<KnowledgeReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(article);

        var voteError = await Record.ExceptionAsync(() => new VoteArticleUseCase(queries.Object, votes.Object, user.Object, Mock.Of<IClock>()).ExecuteAsync(articleId, true));
        var removeError = await Record.ExceptionAsync(() => new RemoveArticleVoteUseCase(queries.Object, votes.Object, user.Object).ExecuteAsync(articleId));

        Assert.IsAssignableFrom<ConflictException>(voteError);
        Assert.IsAssignableFrom<ConflictException>(removeError);
        votes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RemoveVoteIsIdempotentAndReturnsSummary()
    {
        var articleId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var user = User(userId, requester: true);
        var queries = new Mock<IKnowledgeQueries>();
        var votes = new Mock<IArticleVoteStore>();
        var summary = new ArticleVoteSummaryDto(2, 3, null);
        queries.Setup(q => q.GetByIdAsync(articleId, It.IsAny<KnowledgeReadScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ArticleDto(articleId, ArticleStatus.Published, ArticleVisibility.Public));
        votes.Setup(v => v.RemoveAsync(articleId, userId, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        votes.Setup(v => v.GetSummaryAsync(articleId, userId, It.IsAny<CancellationToken>())).ReturnsAsync(summary);

        var result = await new RemoveArticleVoteUseCase(queries.Object, votes.Object, user.Object).ExecuteAsync(articleId);

        Assert.Equal(summary, result);
        votes.VerifyAll();
    }

    private static Mock<ICurrentUser> User(Guid id, bool requester, bool agent = false)
    {
        var user = new Mock<ICurrentUser>();
        user.SetupGet(value => value.IsAuthenticated).Returns(true);
        user.SetupGet(value => value.UserId).Returns(id.ToString("D"));
        user.Setup(value => value.IsInRole(RoleNames.Requester)).Returns(requester);
        user.Setup(value => value.IsInRole(RoleNames.Agent)).Returns(agent);
        user.Setup(value => value.IsInRole(RoleNames.Admin)).Returns(false);
        return user;
    }

    private static ArticleDto ArticleDto(Guid id, ArticleStatus status, ArticleVisibility visibility)
    {
        var now = DateTime.UtcNow;
        return new ArticleDto(id, "Article", "Content", status, Guid.NewGuid(), 1, 1, [], now, now, null, null, visibility);
    }
}
