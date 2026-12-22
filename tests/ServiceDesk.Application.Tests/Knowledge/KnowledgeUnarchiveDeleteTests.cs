using Moq;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Knowledge;

public sealed class KnowledgeUnarchiveDeleteTests
{
    private readonly Mock<IKnowledgeWriter> _writer = new();
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly Guid _authorId = Guid.NewGuid();
    private readonly Guid _otherAgentId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    public KnowledgeUnarchiveDeleteTests()
    {
        _clock.SetupGet(c => c.UtcNow).Returns(_now);
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_authorId.ToString());
    }

    // ==================== UNARCHIVE ====================

    [Fact]
    public async Task Unarchive_WhenUserIsRequester_ThrowsUnauthorizedAccessException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(false);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(Guid.NewGuid(), 1u)));
    }

    [Fact]
    public async Task Unarchive_WhenAuthorAgent_MovesArchivedToDraftWithoutClearingVersion()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);

        var article = Article.CreateDraft(_authorId, "Archived Guide", "Content valid ten chars", ["tag"], _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        article.Archive(_now.UtcDateTime);

        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.UpdateArticleAsync(article, 2u, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.SetupSequence(w => w.GetRevision(article)).Returns(2u).Returns(3u);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        var result = await useCase.ExecuteAsync(new UnarchiveArticleCommand(article.Id, 2u));

        Assert.Equal(ArticleStatus.Draft, result.Status);
        Assert.Null(result.ArchivedAt);
        Assert.Equal(3u, result.Revision);
        _writer.Verify(w => w.UpdateArticleAsync(article, 2u, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Unarchive_WhenNonAuthorAgent_ThrowsUnauthorizedAccessException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);
        _user.SetupGet(u => u.UserId).Returns(_otherAgentId.ToString());

        var article = Article.CreateDraft(_authorId, "Archived Guide", "Content valid ten chars", null, _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        article.Archive(_now.UtcDateTime);

        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(article.Id, 1u)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0u)]
    public async Task Unarchive_WhenExpectedRevisionMissingOrZero_ThrowsArgumentException(uint? revision)
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Archived Guide", "Content valid ten chars", null, _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        article.Archive(_now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(article.Id, revision)));
    }

    [Fact]
    public async Task Unarchive_WhenRevisionMismatch_ThrowsConcurrencyConflictException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Archived Guide", "Content valid ten chars", null, _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        article.Archive(_now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.GetRevision(article)).Returns(10u);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(article.Id, 5u)));
    }

    [Fact]
    public async Task Unarchive_WhenArticleIsPublished_ThrowsInvalidOperationException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Published Guide", "Content valid ten chars", null, _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.GetRevision(article)).Returns(1u);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(article.Id, 1u)));
    }

    [Fact]
    public async Task Unarchive_WhenNotFound_ThrowsKeyNotFoundException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(true);
        _writer.Setup(w => w.GetForUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((Article?)null);

        var useCase = new UnarchiveArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            useCase.ExecuteAsync(new UnarchiveArticleCommand(Guid.NewGuid(), 1u)));
    }

    // ==================== DELETE DRAFT ====================

    [Fact]
    public async Task DeleteDraft_WhenUserIsRequester_ThrowsUnauthorizedAccessException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(false);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(Guid.NewGuid())));
    }

    [Fact]
    public async Task DeleteDraft_WhenExpectedRevisionIsZero_ThrowsArgumentException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(Guid.NewGuid(), 0u)));
    }

    [Fact]
    public async Task DeleteDraft_WhenNotFound_ThrowsKeyNotFoundException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(true);
        _writer.Setup(w => w.GetForUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((Article?)null);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(Guid.NewGuid(), 1u)));
    }

    [Fact]
    public async Task DeleteDraft_WhenNonAuthorAgent_ThrowsUnauthorizedAccessException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);
        _user.SetupGet(u => u.UserId).Returns(_otherAgentId.ToString());

        var article = Article.CreateDraft(_authorId, "Draft", "Content valid ten chars", null, _now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(article.Id, 1u)));
    }

    [Fact]
    public async Task DeleteDraft_WhenRevisionMismatch_ThrowsConcurrencyConflictException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Draft", "Content valid ten chars", null, _now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.GetRevision(article)).Returns(7u);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(article.Id, 3u)));
        _writer.Verify(w => w.DeleteDraftAsync(It.IsAny<Article>(), It.IsAny<uint?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ArticleStatus.Published)]
    [InlineData(ArticleStatus.Archived)]
    public async Task DeleteDraft_WhenNotDraft_ThrowsConflictException(ArticleStatus status)
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Non-Draft", "Content valid ten chars", null, _now.UtcDateTime);
        article.Publish(_authorId, _now.UtcDateTime);
        if (status == ArticleStatus.Archived) article.Archive(_now.UtcDateTime);

        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.GetRevision(article)).Returns(2u);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await Assert.ThrowsAsync<ArticleStateConflictException>(() =>
            useCase.ExecuteAsync(new DeleteDraftArticleCommand(article.Id, 2u)));
        _writer.Verify(w => w.DeleteDraftAsync(It.IsAny<Article>(), It.IsAny<uint?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteDraft_WhenDraftAndAuthorized_DeletesViaWriter()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(true);
        var article = Article.CreateDraft(_authorId, "Draft", "Content valid ten chars", null, _now.UtcDateTime);
        _writer.Setup(w => w.GetForUpdateAsync(article.Id, It.IsAny<CancellationToken>())).ReturnsAsync(article);
        _writer.Setup(w => w.GetRevision(article)).Returns(4u);

        var useCase = new DeleteDraftArticleUseCase(_writer.Object, _user.Object);
        await useCase.ExecuteAsync(new DeleteDraftArticleCommand(article.Id, 4u));

        _writer.Verify(w => w.DeleteDraftAsync(article, 4u, It.IsAny<CancellationToken>()), Times.Once);
    }
}
