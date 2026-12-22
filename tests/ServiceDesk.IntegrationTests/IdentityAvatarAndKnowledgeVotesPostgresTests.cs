using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class IdentityAvatarAndKnowledgeVotesPostgresTests(TicketIdempotencyPostgresFixture fixture)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    private const string Password = "Test@1234";

    [Fact]
    public async Task LogoutRevokesOnlyCurrentAccessTokenJti()
    {
        var user = await CreateUserAsync();
        using var client = fixture.First!.CreateClient();
        var current = await LoginAsync(client, user);
        var otherDevice = await LoginAsync(client, user);

        using var revoke = new HttpRequestMessage(HttpMethod.Post, "/api/auth/revoke");
        revoke.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        revoke.Content = JsonContent.Create(new { refreshToken = current.RefreshToken });
        using var revoked = await client.SendAsync(revoke);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        using var currentRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        currentRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var currentResponse = await client.SendAsync(currentRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, currentResponse.StatusCode);

        using var otherRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        otherRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", otherDevice.Token);
        using var otherResponse = await client.SendAsync(otherRequest);
        Assert.Equal(HttpStatusCode.OK, otherResponse.StatusCode);
    }

    [Fact]
    public async Task AvatarCanBeSetAndClearedAndIsReturnedToAdminList()
    {
        var requester = await CreateUserAsync();
        var admin = await CreateUserAsync();
        await using (var scope = fixture.First!.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var adminUser = await users.FindByIdAsync(admin.UserId);
            Assert.NotNull(adminUser);
            Assert.True((await users.AddToRoleAsync(adminUser!, RoleNames.Admin)).Succeeded);
        }

        await using var host = fixture.First!.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var storage = new Mock<IObjectStorageService>();
            storage.SetupGet(value => value.DefaultBucket).Returns("servicedesk-test");
            storage.SetupGet(value => value.DownloadExpirySeconds).Returns(300);
            storage.Setup(value => value.GetPresignedDownloadUrlAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
                .ReturnsAsync((string bucket, string key, int _, CancellationToken _, bool _) => $"https://test-storage/{bucket}/{key}");
            services.RemoveAll<IObjectStorageService>();
            services.AddSingleton(storage.Object);
        }));
        using var client = host.CreateClient();
        var requesterSession = await LoginAsync(client, requester);
        const string avatarUrl = "https://images.example.test/avatar.png";
        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requesterSession.Token);
            request.Content = JsonContent.Create(new { fullName = requester.FullName, phoneNumber = (string?)null, avatarUrl });
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(avatarUrl, (await response.Content.ReadFromJsonAsync<UserInfo>())!.AvatarUrl);
        }

        var adminSession = await LoginAsync(client, admin);
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/admin/users?query={Uri.EscapeDataString(requester.Email)}"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminSession.Token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = (await response.Content.ReadFromJsonAsync<AdminUserPage>())!;
            Assert.Equal(avatarUrl, Assert.Single(page.Items, row => row.UserId == requester.UserId).AvatarUrl);
        }

        var storageKey = $"avatars/{requester.UserId}/{Guid.NewGuid():N}.webp";
        await using (var context = fixture.CreateContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE public.user_profiles SET avatar_url = NULL, avatar_storage_key = {storageKey} WHERE user_id = {requester.UserId}");
        }
        var signedAvatarUrl = $"https://test-storage/servicedesk-test/{storageKey}";
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requesterSession.Token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(signedAvatarUrl, (await response.Content.ReadFromJsonAsync<UserInfo>())!.AvatarUrl);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/admin/users?query={Uri.EscapeDataString(requester.Email)}"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminSession.Token);
            using var response = await client.SendAsync(request);
            var page = (await response.Content.ReadFromJsonAsync<AdminUserPage>())!;
            Assert.Equal(signedAvatarUrl, Assert.Single(page.Items, row => row.UserId == requester.UserId).AvatarUrl);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requesterSession.Token);
            request.Content = JsonContent.Create(new { fullName = requester.FullName, phoneNumber = (string?)null, clearAvatar = true });
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null((await response.Content.ReadFromJsonAsync<UserInfo>())!.AvatarUrl);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/admin/users?query={Uri.EscapeDataString(requester.Email)}"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminSession.Token);
            using var response = await client.SendAsync(request);
            var page = (await response.Content.ReadFromJsonAsync<AdminUserPage>())!;
            Assert.Null(Assert.Single(page.Items, row => row.UserId == requester.UserId).AvatarUrl);
        }
    }

    [Fact]
    public async Task ProfileRejectsUnsafeAvatarUrlOverHttp()
    {
        var requester = await CreateUserAsync();
        using var client = fixture.First!.CreateClient();
        var session = await LoginAsync(client, requester);

        using var response = await SendAuthorizedJsonAsync(client, session.Token, HttpMethod.Put, "/api/auth/me",
            new { avatarUrl = "https://example.test/avatar.png\r\nInjected: value" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BrowserSessionLogoutRevokesAccessTokenFromHttpOnlyCookie()
    {
        var requester = await CreateUserAsync();
        using var client = fixture.First!.CreateClient();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        login.Headers.Add("X-Web-Session", "1");
        login.Content = JsonContent.Create(new { email = requester.Email, password = Password });
        using var loggedIn = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.OK, loggedIn.StatusCode);
        var session = (await loggedIn.Content.ReadFromJsonAsync<AuthResult>())!;

        using var revoke = new HttpRequestMessage(HttpMethod.Post, "/api/auth/revoke");
        revoke.Headers.Add("X-Web-Session", "1");
        revoke.Content = JsonContent.Create(new { refreshToken = session.RefreshToken });
        using var revoked = await client.SendAsync(revoke);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        using var currentRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        currentRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using var currentResponse = await client.SendAsync(currentRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, currentResponse.StatusCode);
    }

    [Fact]
    public async Task VotesUpsertRemoveAndAppearInArticleReadsAndSearch()
    {
        var requester = await CreateUserAsync();
        var keyword = $"vote{Guid.NewGuid():N}"[..12];
        var now = DateTime.UtcNow;
        var article = Article.CreateDraft(Guid.Parse(requester.UserId), $"Helpful article {keyword}", "Steps to resolve a common account problem.", [keyword], now);
        article.Publish(Guid.Parse(requester.UserId), now.AddSeconds(1));
        var internalArticle = Article.CreateDraft(Guid.NewGuid(), $"Internal article {keyword}", "Staff only details.", [keyword], now, ArticleVisibility.Internal);
        internalArticle.Publish(internalArticle.AuthorId, now.AddSeconds(1));
        await using (var context = fixture.CreateContext())
        {
            context.Articles.AddRange(article, internalArticle);
            await context.SaveChangesAsync();
        }
        var articleId = article.Id;
        var internalId = internalArticle.Id;

        using var client = fixture.First!.CreateClient();
        var session = await LoginAsync(client, requester);
        async Task<HttpResponseMessage> VoteAsync(bool isHelpful)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, $"/api/knowledge/articles/{articleId}/vote");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            request.Content = JsonContent.Create(new { isHelpful });
            return await client.SendAsync(request);
        }

        using (var helpful = await VoteAsync(true))
        {
            Assert.Equal(HttpStatusCode.OK, helpful.StatusCode);
            var summary = (await helpful.Content.ReadFromJsonAsync<ArticleVoteSummaryDto>())!;
            Assert.Equal(new ArticleVoteSummaryDto(1, 0, true), summary);
        }
        using (var notHelpful = await VoteAsync(false))
        {
            Assert.Equal(HttpStatusCode.OK, notHelpful.StatusCode);
            Assert.Equal(new ArticleVoteSummaryDto(0, 1, false), await notHelpful.Content.ReadFromJsonAsync<ArticleVoteSummaryDto>());
        }

        using (var detail = await GetAuthorizedAsync(client, session.Token, $"/api/knowledge/articles/{articleId}"))
        {
            var result = (await detail.Content.ReadFromJsonAsync<ArticleDto>())!;
            Assert.Equal(0, result.HelpfulCount);
            Assert.Equal(1, result.NotHelpfulCount);
            Assert.False(result.MyVote);
        }
        using (var search = await GetAuthorizedAsync(client, session.Token, $"/api/knowledge/articles/search?query={keyword}"))
        {
            var result = (await search.Content.ReadFromJsonAsync<PagedArticleResult>())!;
            var searched = Assert.Single(result.Items, item => item.Id == articleId);
            Assert.Equal(1, searched.NotHelpfulCount);
            Assert.False(searched.MyVote);
        }
        using (var internalVote = await SendAuthorizedJsonAsync(client, session.Token,
                   HttpMethod.Put, $"/api/knowledge/articles/{internalId}/vote", new { isHelpful = true }))
        {
            Assert.Equal(HttpStatusCode.NotFound, internalVote.StatusCode);
        }
        using (var removed = await SendAuthorizedAsync(client, session.Token, HttpMethod.Delete, $"/api/knowledge/articles/{articleId}/vote"))
        {
            Assert.Equal(new ArticleVoteSummaryDto(0, 0, null), await removed.Content.ReadFromJsonAsync<ArticleVoteSummaryDto>());
        }
    }

    [Fact]
    public async Task StaffCannotVoteOnDraftOrArchivedArticles()
    {
        var staff = await CreateUserAsync();
        await using (var scope = fixture.First!.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(staff.UserId))!, RoleNames.Agent)).Succeeded);
        }

        var now = DateTime.UtcNow;
        var draft = Article.CreateDraft(Guid.Parse(staff.UserId), $"Draft vote {Guid.NewGuid():N}"[..20], "Draft article content for vote test.", [], now);
        var archived = Article.CreateDraft(Guid.Parse(staff.UserId), $"Archived vote {Guid.NewGuid():N}"[..23], "Archived article content for vote test.", [], now);
        archived.Publish(Guid.Parse(staff.UserId), now.AddSeconds(1));
        archived.Archive(now.AddSeconds(2));
        await using (var context = fixture.CreateContext())
        {
            context.Articles.AddRange(draft, archived);
            await context.SaveChangesAsync();
        }

        using var client = fixture.First!.CreateClient();
        var session = await LoginAsync(client, staff);
        using (var response = await SendAuthorizedJsonAsync(client, session.Token, HttpMethod.Put,
                   $"/api/knowledge/articles/{draft.Id}/vote", new { isHelpful = true }))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await SendAuthorizedJsonAsync(client, session.Token, HttpMethod.Put,
                   $"/api/knowledge/articles/{archived.Id}/vote", new { isHelpful = true }))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task ConcurrentVotesOnOneArticleUpsertWithoutUniqueViolation()
    {
        var requester = await CreateUserAsync();
        var now = DateTime.UtcNow;
        var article = Article.CreateDraft(Guid.Parse(requester.UserId), $"Concurrent vote {Guid.NewGuid():N}"[..25], "Concurrent article content for vote test.", [], now);
        article.Publish(Guid.Parse(requester.UserId), now.AddSeconds(1));
        await using (var context = fixture.CreateContext())
        {
            context.Articles.Add(article);
            await context.SaveChangesAsync();
        }
        using var client = fixture.First!.CreateClient();
        var session = await LoginAsync(client, requester);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(index =>
            SendAuthorizedJsonAsync(client, session.Token, HttpMethod.Put,
                $"/api/knowledge/articles/{article.Id}/vote", new { isHelpful = index % 2 == 0 })));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var verifyContext = fixture.CreateContext();
        Assert.Equal(1, await verifyContext.Set<ArticleVote>().CountAsync(vote => vote.ArticleId == article.Id));
    }

    private async Task<UserInfo> CreateUserAsync()
    {
        await using var scope = fixture.First!.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
            .CreateRequesterAsync($"upgrade-{Guid.NewGuid():N}@test.invalid", Password, "Vote Test", default)).User!;
    }

    private static async Task<AuthResult> LoginAsync(HttpClient client, UserInfo user)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResult>())!;
    }

    private static Task<HttpResponseMessage> GetAuthorizedAsync(HttpClient client, string? token, string route) =>
        SendAuthorizedAsync(client, token, HttpMethod.Get, route);

    private static Task<HttpResponseMessage> SendAuthorizedAsync(HttpClient client, string? token, HttpMethod method, string route) =>
        SendAuthorizedAsync(client, token, method, route, null);

    private static async Task<HttpResponseMessage> SendAuthorizedJsonAsync(HttpClient client, string? token, HttpMethod method, string route, object body)
    {
        var request = new HttpRequestMessage(method, route)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAuthorizedAsync(HttpClient client, string? token, HttpMethod method, string route, object? body)
    {
        var request = new HttpRequestMessage(method, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }
}
