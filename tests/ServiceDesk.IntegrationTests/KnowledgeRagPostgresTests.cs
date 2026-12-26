using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Moq;
using ServiceDesk.Modules.AIAssistance;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Infrastructure;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.Knowledge;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Authoring;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Platform;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Testcontainers.PostgreSql;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class KnowledgeRagPostgresTests : IAsyncLifetime
{
    private const string ServiceToken = "integration-rag-service-token-at-least-32-chars";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(TestPostgresImages.PgVector17)
        .WithDatabase("knowledge_rag_tests")
        .WithUsername("test")
        .WithPassword("test")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await TestDatabase.PrepareAsync(_postgres.GetConnectionString(), demo: false);
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private ServiceProvider BuildProvider(
        ICurrentUser currentUser,
        Func<HttpRequestMessage, Task<HttpResponseMessage>> aiHandler,
        string? profileHash = null,
        ILoggerProvider? loggerProvider = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = _postgres.GetConnectionString(),
            ["Ai:Enabled"] = "true",
            ["Ai:Endpoint"] = "http://ai-service.test",
            ["Ai:BearerToken"] = ServiceToken,
            ["Ai:TimeoutSeconds"] = "5",
            ["KnowledgeIndex:Enabled"] = "true",
            ["KnowledgeIndex:Endpoint"] = "http://ai-service.test",
            ["KnowledgeIndex:BearerToken"] = ServiceToken,
            ["KnowledgeIndex:TimeoutSeconds"] = "15",
            ["KnowledgeIndex:ProfileHash"] = profileHash
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging(builder => { if (loggerProvider is not null) builder.AddProvider(loggerProvider); });
        services.AddPersistence(config);
        services.AddClock();
        services.AddScoped(_ => currentUser);
        services.AddKnowledgeModule();
        services.AddAIAssistanceModule(config);

        var stub = new StubHandler(aiHandler);
        services.AddScoped<HttpEmbeddingService>(sp => new HttpEmbeddingService(
            new HttpClient(stub),
            sp.GetRequiredService<IOptions<KnowledgeIndexOptions>>(),
            sp.GetRequiredService<IOptions<AiOptions>>(),
            sp.GetRequiredService<RagCircuit>()));
        services.AddScoped<HttpRagSynthesizer>(sp => new HttpRagSynthesizer(
            new HttpClient(stub),
            sp.GetRequiredService<IOptions<KnowledgeIndexOptions>>(),
            sp.GetRequiredService<IOptions<AiOptions>>(),
            sp.GetRequiredService<RagCircuit>(),
            sp.GetRequiredService<IClock>()));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact]
    public async Task ProfileHashMismatchRemainsFailedAcrossTwoPollsAndLogsNoSecrets()
    {
        var configuredHash = new string('a', 64);
        var preparedHash = new string('b', 64);
        var admin = Mock.Of<ICurrentUser>(user => user.IsAuthenticated && user.UserId == Guid.NewGuid().ToString() && user.IsInRole(RoleNames.Admin));
        var logs = new CapturingLoggerProvider();
        await using var provider = BuildProvider(admin, async request =>
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()).RootElement;
            var response = new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                articleId = body.GetProperty("articleId").GetGuid(),
                articleVersionId = body.GetProperty("articleVersionId").GetGuid(),
                versionNumber = body.GetProperty("versionNumber").GetInt32(),
                sourceHash = body.GetProperty("sourceHash").GetString(),
                profileId = KnowledgeIndexJob.DefaultProfileId,
                profileHash = preparedHash,
                chunks = new[]
                {
                    new
                    {
                        chunkId = new string('c', 64),
                        index = 0,
                        text = body.GetProperty("content").GetString(),
                        textHash = new string('d', 64),
                        headingPath = new[] { body.GetProperty("title").GetString() },
                        tokenCount = 8,
                        embedding = UnitVector(0)
                    }
                }
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json")
            };
        }, configuredHash, logs);

        Guid articleId;
        await using (var scope = provider.CreateAsyncScope())
        {
            var draft = await scope.ServiceProvider.GetRequiredService<ICreateDraftArticle>()
                .ExecuteAsync(new CreateDraftArticleCommand("Hash mismatch", "A sufficiently long knowledge article body.", ["hash"]));
            articleId = draft.Id;
            await scope.ServiceProvider.GetRequiredService<IPublishArticle>()
                .ExecuteAsync(new PublishArticleCommand(draft.Id, draft.Revision));
        }

        for (var poll = 0; poll < 2; poll++)
        {
            await using var scope = provider.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<IProcessKnowledgeIndexJobs>();
            await processor.RunBatchAsync(maxJobs: 10);
            var job = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().KnowledgeIndexJobs.AsNoTracking()
                .SingleAsync(value => value.ArticleId == articleId);
            job.Status.Should().Be(KnowledgeIndexJob.StatusFailed);
            job.Attempts.Should().Be(1);
            job.FailureCode.Should().Be("profile_hash_mismatch");
        }

        var warning = Assert.Single(logs.Messages, message => message.Contains("profile hash differs", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(configuredHash, warning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(preparedHash, warning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(articleId.ToString(), warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PublishIndexSearchRepublishArchiveAndAclIsolation_WorkEndToEnd()
    {
        var adminId = Guid.NewGuid().ToString();
        var admin = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == adminId && u.IsInRole(RoleNames.Admin));
        var failAi = false;

        await using var provider = BuildProvider(admin, async req =>
        {
            if (failAi) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var json = await req.Content!.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var path = req.RequestUri!.AbsolutePath;
            var requestId = root.GetProperty("requestId").GetGuid();

            object responseObj = path switch
            {
                "/v1/knowledge-indexes:prepare" => new
                {
                    requestId,
                    articleId = root.GetProperty("articleId").GetGuid(),
                    articleVersionId = root.GetProperty("articleVersionId").GetGuid(),
                    versionNumber = root.GetProperty("versionNumber").GetInt32(),
                    sourceHash = root.GetProperty("sourceHash").GetString(),
                    profileId = KnowledgeIndexJob.DefaultProfileId,
                    profileHash = new string('f', 64),
                    chunks = new[]
                    {
                        new
                        {
                            chunkId = new string(root.GetProperty("versionNumber").GetInt32() == 1 ? '1' : '2', 64),
                            index = 0,
                            text = root.GetProperty("content").GetString(),
                            textHash = new string('a', 64),
                            headingPath = new[] { root.GetProperty("title").GetString(), "Guide" },
                            tokenCount = 12,
                            embedding = UnitVector(0)
                        }
                    }
                },
                "/v1/embeddings:query" => new
                {
                    requestId,
                    profileId = KnowledgeIndexJob.DefaultProfileId,
                    model = "intfloat/multilingual-e5-small",
                    dimensions = KnowledgeIndexJob.VectorDimensions,
                    vector = UnitVector(0)
                },
                "/v1/rag:synthesize" => new
                {
                    requestId,
                    outcome = "Answered",
                    answer = "Hướng dẫn từ Kho tri thức.",
                    model = "extractive-v1",
                    confidence = "High",
                    score = 1.0,
                    citations = root.GetProperty("retrievedChunks").EnumerateArray().Select(c => new
                    {
                        articleId = c.GetProperty("articleId").GetGuid(),
                        title = c.GetProperty("title").GetString(),
                        section = c.GetProperty("section").GetString(),
                        snippet = c.GetProperty("snippet").GetString(),
                        score = c.GetProperty("score").GetDouble(),
                        version = c.GetProperty("version").GetInt32(),
                        publishedAt = c.GetProperty("publishedAt").GetString()
                    }).ToArray()
                },
                _ => throw new InvalidOperationException($"Unexpected path {path}")
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(responseObj), Encoding.UTF8, "application/json")
            };
        });

        Guid publishedId;
        uint publishedRev;
        Guid draftId;

        await using (var scope = provider.CreateAsyncScope())
        {
            var createDraft = scope.ServiceProvider.GetRequiredService<ICreateDraftArticle>();
            var publish = scope.ServiceProvider.GetRequiredService<IPublishArticle>();

            var draft = await createDraft.ExecuteAsync(new CreateDraftArticleCommand("VPN Setup", "Khởi động lại ứng dụng VPN công ty và kiểm tra DNS.", ["vpn"]));
            var published = await publish.ExecuteAsync(new PublishArticleCommand(draft.Id, draft.Revision));
            publishedId = published.Id;
            publishedRev = published.Revision;

            var unpublished = await createDraft.ExecuteAsync(new CreateDraftArticleCommand("Secret Draft", "Nội dung nháp tuyệt mật không được rò rỉ qua RAG.", ["secret"]));
            draftId = unpublished.Id;

            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.KnowledgeIndexJobs.CountAsync(j => j.ArticleId == publishedId && j.Status == KnowledgeIndexJob.StatusPending))
                .Should().Be(1);

            // Inject a chunk row linked to the Draft article to test ACL isolation at the SQL boundary.
            var versionId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.article_versions ("Id", article_id, version_number, title, content, published_by_id, published_at)
                VALUES ({versionId}, {draftId}, 1, 'Secret Draft', 'Nội dung nháp tuyệt mật không được rò rỉ qua RAG.', {Guid.Parse(adminId)}, {DateTime.UtcNow});
                """);
            var vecLiteral = PostgresKnowledgeIndexStore.FormatVectorLiteral(UnitVector(0));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.knowledge_chunks (
                    id, chunk_key, article_id, article_version_id, version_number,
                    profile_id, profile_hash, chunk_index, section, content,
                    text_hash, token_count, embedding, is_active, published_at, indexed_at
                ) VALUES (
                    {Guid.NewGuid()}, {new string('d', 64)}, {draftId}, {versionId}, 1,
                    {KnowledgeIndexJob.DefaultProfileId}, {new string('e', 64)}, 0, 'Secret', 'Secret Draft Content',
                    {new string('f', 64)}, 5, CAST({vecLiteral} AS vector), TRUE, {DateTime.UtcNow}, {DateTime.UtcNow}
                );
                """);
        }

        // Process indexing jobs
        await using (var scope = provider.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<IProcessKnowledgeIndexJobs>();
            var sweep = await processor.RunBatchAsync(maxJobs: 10);
            sweep.SucceededCount.Should().Be(1);
            sweep.FailedCount.Should().Be(0);

            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var succeededJob = await db.KnowledgeIndexJobs.SingleAsync(job => job.ArticleId == publishedId);
            var originalHash = succeededJob.ProfileHash;
            var published = await db.Articles.SingleAsync(article => article.Id == publishedId);
            var version = await db.ArticleVersions.SingleAsync(value => value.ArticleId == publishedId && value.VersionNumber == published.Version);
            var nullHashStore = new PostgresKnowledgeIndexStore(
                db,
                Options.Create(new KnowledgeIndexOptions { Enabled = true, ProfileId = KnowledgeIndexJob.DefaultProfileId }),
                scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>(),
                scope.ServiceProvider.GetRequiredService<IClock>());
            await nullHashStore.EnqueueIfMissingAsync(
                new KnowledgeArticleIndexSnapshotDto(published.Id, version.Id, version.VersionNumber, version.Title, version.Content, version.PublishedAt),
                KnowledgeIndexJob.DefaultProfileId, KnowledgeIndexJob.ComputeSnapshotHash(version.Title, version.Content), default, null);
            succeededJob = await db.KnowledgeIndexJobs.SingleAsync(job => job.ArticleId == publishedId);
            succeededJob.Status.Should().Be(KnowledgeIndexJob.StatusSucceeded);
            succeededJob.ProfileHash.Should().Be(originalHash);

            var driftHash = new string('a', 64);
            var store = new PostgresKnowledgeIndexStore(
                scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
                Options.Create(new KnowledgeIndexOptions
                {
                    Enabled = true,
                    Endpoint = "http://ai-service.test",
                    BearerToken = ServiceToken,
                    ProfileId = KnowledgeIndexJob.DefaultProfileId,
                    ProfileHash = driftHash
                }),
                scope.ServiceProvider.GetRequiredService<IOptions<AiOptions>>(),
                scope.ServiceProvider.GetRequiredService<IClock>());
            (await store.EnqueueMissingPublishedAsync(KnowledgeIndexJob.DefaultProfileId, 50, default, driftHash)).Should().Be(1);
            var reindexJob = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().KnowledgeIndexJobs.AsNoTracking()
                .SingleAsync(job => job.ArticleId == publishedId);
            reindexJob.Status.Should().Be(KnowledgeIndexJob.StatusPending);
            reindexJob.ProfileHash.Should().Be(driftHash);
            (await store.SearchPublishedAsync(UnitVector(0), KnowledgeIndexJob.DefaultProfileId, 5, 0.35,
                profileHash: driftHash)).Should().BeEmpty();
        }

        // Query RAG suggestions — Draft article must NEVER leak!
        var ticketId = Guid.NewGuid();
        var ticketBridge = new Mock<ITicketTriageBridge>();
        ticketBridge.Setup(b => b.GetSnapshotAsync(ticketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketTriageSnapshotDto(ticketId, 1, "VPN lỗi", "Không vào được VPN", "VPN", Guid.NewGuid(), CanTriage: true));

        await using (var scope = provider.CreateAsyncScope())
        {
            var rag = new GetTicketRagSuggestionsUseCase(
                ticketBridge.Object,
                scope.ServiceProvider.GetRequiredService<IEmbeddingService>(),
                scope.ServiceProvider.GetRequiredService<IKnowledgeVectorSearch>(),
                scope.ServiceProvider.GetRequiredService<IRagSynthesizer>(),
                scope.ServiceProvider.GetRequiredService<IKnowledgeIndexClient>(),
                admin,
                scope.ServiceProvider.GetRequiredService<IClock>());
            var result = await rag.ExecuteAsync(ticketId);
            result.Outcome.Should().Be("Answered");
            result.Citations.Should().ContainSingle(c => c.ArticleId == publishedId && c.Version == 1 && c.Score >= 0.35);
            result.Citations.Should().NotContain(c => c.ArticleId == draftId);
        }

        // Republish v2 -> replaces active chunks with version 2
        await using (var scope = provider.CreateAsyncScope())
        {
            var republish = scope.ServiceProvider.GetRequiredService<IRepublishArticle>();
            var updated = await republish.ExecuteAsync(new RepublishArticleCommand(
                publishedId, "VPN Setup v2", "Cập nhật hướng dẫn VPN mới nhất cho nhân viên.", ["vpn"], publishedRev));
            publishedRev = updated.Revision;

            var processor = scope.ServiceProvider.GetRequiredService<IProcessKnowledgeIndexJobs>();
            var sweep = await processor.RunBatchAsync(maxJobs: 10);
            sweep.SucceededCount.Should().Be(1);

            var search = scope.ServiceProvider.GetRequiredService<IKnowledgeVectorSearch>();
            var hits = await search.SearchPublishedAsync(UnitVector(0), KnowledgeIndexJob.DefaultProfileId, 5, 0.35);
            hits.Should().ContainSingle(h => h.ArticleId == publishedId && h.Version == 2);
        }

        // Archive -> deactivates chunks immediately so RAG returns NoEvidence
        await using (var scope = provider.CreateAsyncScope())
        {
            var archive = scope.ServiceProvider.GetRequiredService<IArchiveArticle>();
            await archive.ExecuteAsync(new ArchiveArticleCommand(publishedId, publishedRev));

            var search = scope.ServiceProvider.GetRequiredService<IKnowledgeVectorSearch>();
            var hits = await search.SearchPublishedAsync(UnitVector(0), KnowledgeIndexJob.DefaultProfileId, 5, 0.35);
            hits.Should().BeEmpty();
        }

        // AI outage -> categorized upstream failure for the HTTP endpoint
        failAi = true;
        await using (var scope = provider.CreateAsyncScope())
        {
            var rag = new GetTicketRagSuggestionsUseCase(
                ticketBridge.Object,
                scope.ServiceProvider.GetRequiredService<IEmbeddingService>(),
                scope.ServiceProvider.GetRequiredService<IKnowledgeVectorSearch>(),
                scope.ServiceProvider.GetRequiredService<IRagSynthesizer>(),
                scope.ServiceProvider.GetRequiredService<IKnowledgeIndexClient>(),
                admin,
                scope.ServiceProvider.GetRequiredService<IClock>());
            var failure = await Assert.ThrowsAsync<RagUpstreamException>(() => rag.ExecuteAsync(ticketId));
            failure.Outcome.Should().Be("Unavailable");
            failure.Message.Should().Be("ai_unavailable");
        }
    }

    private static float[] UnitVector(int hotIndex)
    {
        var vector = new float[KnowledgeIndexJob.VectorDimensions];
        vector[hotIndex] = 1.0f;
        return vector;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages => _messages;
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_messages);
        public void Dispose() { }

        private sealed class CapturingLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) lock (messages) messages.Add(formatter(state, exception));
            }
        }
    }
}
