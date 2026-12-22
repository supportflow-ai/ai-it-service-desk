using Moq;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Application.Reading;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Knowledge;

public sealed class KnowledgeVisibilityTests
{
    private readonly Mock<IKnowledgeQueries> _queries = new();
    private readonly Mock<IKnowledgeWriter> _writer = new();
    private readonly Mock<ICurrentUser> _user = new();
    private readonly Mock<IClock> _clock = new();
    private readonly Guid _authorId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    public KnowledgeVisibilityTests()
    {
        _clock.SetupGet(c => c.UtcNow).Returns(_now);
        _user.SetupGet(u => u.IsAuthenticated).Returns(true);
        _user.SetupGet(u => u.UserId).Returns(_authorId.ToString());
    }

    [Fact]
    public async Task Search_WhenRequesterRequestsInternalVisibility_ReturnsEmptyWithoutQuerying()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(false);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);

        var useCase = new SearchKnowledgeUseCase(_queries.Object, _user.Object);
        var result = await useCase.ExecuteAsync(new SearchKnowledgeQuery(
            Query: "runbook",
            Visibility: ArticleVisibility.Internal,
            Page: 1,
            PageSize: 10));

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal(0, result.TotalPages);
        _queries.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Search_WhenRequesterRequestsPublicVisibility_CallsSearchPublished()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(false);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);
        _queries.Setup(q => q.SearchPublishedAsync("vpn", null, 1, 10, It.IsAny<CancellationToken>(), _authorId))
            .ReturnsAsync(new PagedArticleResult([], 1, 10, 0, 0));

        var useCase = new SearchKnowledgeUseCase(_queries.Object, _user.Object);
        await useCase.ExecuteAsync(new SearchKnowledgeQuery(Query: "vpn", Visibility: ArticleVisibility.Public));

        _queries.Verify(q => q.SearchPublishedAsync("vpn", null, 1, 10, It.IsAny<CancellationToken>(), _authorId), Times.Once);
    }

    [Fact]
    public async Task Search_WhenAgentRequestsInternalVisibility_PassesVisibilityToSearchStaff()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);
        _queries.Setup(q => q.SearchStaffAsync(
                "runbook", null, ArticleStatus.Published, ArticleVisibility.Internal,
                It.IsAny<KnowledgeReadScope.Author>(), 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedArticleResult([], 1, 10, 0, 0));

        var useCase = new SearchKnowledgeUseCase(_queries.Object, _user.Object);
        await useCase.ExecuteAsync(new SearchKnowledgeQuery(
            Query: "runbook", Status: ArticleStatus.Published, Visibility: ArticleVisibility.Internal));

        _queries.Verify(q => q.SearchStaffAsync(
            "runbook", null, ArticleStatus.Published, ArticleVisibility.Internal,
            It.Is<KnowledgeReadScope.Author>(s => s.AuthorId == _authorId), 1, 10, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Search_WhenVisibilityIsInvalid_ThrowsArgumentException()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(true);
        var useCase = new SearchKnowledgeUseCase(_queries.Object, _user.Object);

        await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new SearchKnowledgeQuery(Visibility: (ArticleVisibility)99)));
        _queries.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetTags_PassesCallerReadScopeToQueries()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _queries.Setup(q => q.GetTagsAsync(It.IsAny<KnowledgeReadScope.Author>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var useCase = new GetKnowledgeTagsUseCase(_queries.Object, _user.Object);
        await useCase.ExecuteAsync(new GetKnowledgeTagsQuery());

        _queries.Verify(q => q.GetTagsAsync(
            It.Is<KnowledgeReadScope.Author>(s => s.AuthorId == _authorId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateUpdateRepublish_PropagatesVisibility()
    {
        _user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        _user.Setup(u => u.IsInRole(RoleNames.Admin)).Returns(false);

        Article? saved = null;
        _writer.Setup(w => w.CreateDraftAsync(It.IsAny<Article>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Article a, CancellationToken _) => { saved = a; return a; });
        _writer.Setup(w => w.UpdateArticleAsync(It.IsAny<Article>(), It.IsAny<uint?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Article a, uint? _, CancellationToken _) => a);
        _writer.Setup(w => w.GetRevision(It.IsAny<Article>())).Returns(1u);

        var create = new CreateDraftArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        var created = await create.ExecuteAsync(new CreateDraftArticleCommand(
            "Internal SOP", "Internal runbook content valid", ["sop"], ArticleVisibility.Internal));
        Assert.Equal(ArticleVisibility.Internal, created.Visibility);

        _writer.Setup(w => w.GetForUpdateAsync(created.Id, It.IsAny<CancellationToken>())).ReturnsAsync(saved);

        var update = new UpdateDraftArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        var updated = await update.ExecuteAsync(new UpdateDraftArticleCommand(
            created.Id, "Public Draft", "Updated public content valid", ["guide"], 1u, ArticleVisibility.Public));
        Assert.Equal(ArticleVisibility.Public, updated.Visibility);

        saved!.Publish(_authorId, _now.UtcDateTime);
        var republish = new RepublishArticleUseCase(_writer.Object, _user.Object, _clock.Object);
        var republished = await republish.ExecuteAsync(new RepublishArticleCommand(
            created.Id, "Internal v2", "Republished internal content valid", ["sop"], 1u, ArticleVisibility.Internal));
        Assert.Equal(ArticleVisibility.Internal, republished.Visibility);
    }
}
