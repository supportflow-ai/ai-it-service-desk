using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.Modules.Knowledge.Infrastructure;
using ServiceDesk.SharedKernel.Application;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class KnowledgeFtsAndVisibilityPostgresTests(TicketIdempotencyPostgresFixture fixture)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    [Fact]
    public async Task Fts_MatchesVietnameseUnaccented_AndRanksTitleAboveContent()
    {
        var token = $"fts{Guid.NewGuid():N}"[..10];
        var author = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var titleMatch = Article.CreateDraft(
            author,
            $"Hướng dẫn đặt lại mật khẩu {token}",
            "Liên hệ IT khi gặp sự cố đăng nhập hệ thống.",
            ["password"],
            now,
            ArticleVisibility.Public);
        titleMatch.Publish(author, now);

        var contentMatch = Article.CreateDraft(
            author,
            $"Quy trình xử lý tài khoản {token}",
            "Người dùng cần thực hiện đặt lại mật khẩu qua cổng thông tin nội bộ.",
            ["account"],
            now.AddMinutes(5),
            ArticleVisibility.Public);
        contentMatch.Publish(author, now.AddMinutes(5));

        await using (var setup = fixture.CreateContext())
        {
            setup.Set<Article>().AddRange(titleMatch, contentMatch);
            await setup.SaveChangesAsync();
        }

        await using var db = fixture.CreateContext();
        var queries = new PostgresKnowledgeQueries(db);

        var result = await queries.SearchPublishedAsync($"dat lai mat khau {token}", null, 1, 10);
        result.TotalCount.Should().Be(2);
        result.Items.Select(a => a.Id).Should().ContainInOrder(titleMatch.Id, contentMatch.Id);

        // Input toàn ký tự đặc biệt không sinh lexeme -> fallback sang ILike an toàn (không ném lỗi Postgres).
        var special = await queries.SearchPublishedAsync("!!! ???", null, 1, 10);
        special.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Visibility_IsolatesInternalArticlesFromRequesterAcrossAllQueries()
    {
        var keyword = $"vis{Guid.NewGuid():N}"[..10];
        var secretTag = $"secret-{keyword}";
        var author = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var publicArticle = Article.CreateDraft(
            author,
            $"Public Guide {keyword}",
            "Public troubleshooting guide available to everyone.",
            ["public", keyword],
            now,
            ArticleVisibility.Public);
        publicArticle.Publish(author, now);

        var internalArticle = Article.CreateDraft(
            author,
            $"Internal Runbook {keyword}",
            "Internal root password rotation procedure for IT staff only.",
            [secretTag, keyword],
            now,
            ArticleVisibility.Internal);
        internalArticle.Publish(author, now);

        await using (var setup = fixture.CreateContext())
        {
            setup.Set<Article>().AddRange(publicArticle, internalArticle);
            await setup.SaveChangesAsync();
        }

        await using var db = fixture.CreateContext();
        var queries = new PostgresKnowledgeQueries(db);
        var requesterScope = new KnowledgeReadScope.Public();
        var staffScope = new KnowledgeReadScope.Staff();

        // GetByIdAsync
        (await queries.GetByIdAsync(publicArticle.Id, requesterScope)).Should().NotBeNull();
        (await queries.GetByIdAsync(internalArticle.Id, requesterScope)).Should().BeNull();
        (await queries.GetByIdAsync(internalArticle.Id, staffScope)).Should().NotBeNull();

        // SearchPublishedAsync / SearchStaffAsync
        var pubSearch = await queries.SearchPublishedAsync(keyword, null, 1, 10);
        pubSearch.Items.Should().ContainSingle(a => a.Id == publicArticle.Id);

        var reqForceInternal = await queries.SearchStaffAsync(keyword, null, null, ArticleVisibility.Internal, requesterScope, 1, 10);
        reqForceInternal.TotalCount.Should().Be(0);
        reqForceInternal.Items.Should().BeEmpty();

        var staffInternal = await queries.SearchStaffAsync(keyword, null, null, ArticleVisibility.Internal, staffScope, 1, 10);
        staffInternal.Items.Should().ContainSingle(a => a.Id == internalArticle.Id);

        // GetVersionsAsync
        (await queries.GetVersionsAsync(internalArticle.Id, requesterScope)).Should().BeEmpty();
        (await queries.GetVersionsAsync(internalArticle.Id, staffScope)).Should().HaveCount(1);

        // GetTagsAsync
        var requesterTags = await queries.GetTagsAsync(requesterScope);
        requesterTags.Should().NotContain(t => t.Name == secretTag);
        requesterTags.Single(t => t.Name == keyword).ArticleCount.Should().Be(1);

        var staffTags = await queries.GetTagsAsync(staffScope);
        staffTags.Should().Contain(t => t.Name == secretTag);
        staffTags.Single(t => t.Name == keyword).ArticleCount.Should().Be(2);
    }

    [Fact]
    public async Task Unarchive_And_DeleteDraft_WorkWithConcurrencyLock()
    {
        var author = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var draft = Article.CreateDraft(author, "Draft To Delete", "Temporary draft content here.", ["tmp"], now);
        var archived = Article.CreateDraft(author, "Archived To Restore", "Previously published guide content.", ["arc"], now);
        archived.Publish(author, now);
        archived.Archive(now.AddMinutes(1));

        await using (var setup = fixture.CreateContext())
        {
            setup.Set<Article>().AddRange(draft, archived);
            await setup.SaveChangesAsync();
        }

        // Delete draft succeeds and removes row + tags
        await using (var db = fixture.CreateContext())
        {
            var writer = new PostgresKnowledgeWriter(db);
            var loaded = (await writer.GetForUpdateAsync(draft.Id))!;
            var rev = writer.GetRevision(loaded);
            await writer.DeleteDraftAsync(loaded, rev);
        }

        await using (var verify = fixture.CreateContext())
        {
            (await verify.Set<Article>().AnyAsync(a => a.Id == draft.Id)).Should().BeFalse();
        }

        // Delete non-draft fails with ArticleStateConflictException
        await using (var db = fixture.CreateContext())
        {
            var writer = new PostgresKnowledgeWriter(db);
            var loaded = (await writer.GetForUpdateAsync(archived.Id))!;
            var rev = writer.GetRevision(loaded);
            await Assert.ThrowsAnyAsync<ConflictException>(() => writer.DeleteDraftAsync(loaded, rev));

            // Unarchive moves Archived -> Draft
            loaded.Unarchive(now.AddMinutes(2));
            await writer.UpdateArticleAsync(loaded, rev);
        }

        await using (var verify = fixture.CreateContext())
        {
            var restored = await verify.Set<Article>().SingleAsync(a => a.Id == archived.Id);
            restored.Status.Should().Be(ArticleStatus.Draft);
            restored.ArchivedAt.Should().BeNull();
        }
    }
}
