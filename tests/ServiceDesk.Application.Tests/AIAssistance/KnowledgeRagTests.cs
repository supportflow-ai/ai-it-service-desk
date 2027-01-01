using System.Net;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Infrastructure;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.AIAssistance;

public sealed class KnowledgeRagTests
{
    private const string TestToken = "synthetic-rag-service-token-at-least-32-chars";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    private static float[] UnitVector(int hotIndex = 0)
    {
        var vector = new float[KnowledgeIndexJob.VectorDimensions];
        vector[hotIndex] = 1.0f;
        return vector;
    }

    private static IClock FixedClock() => Mock.Of<IClock>(c => c.UtcNow == FixedNow);

    private static (IOptions<KnowledgeIndexOptions> Ki, IOptions<AiOptions> Ai) EnabledOptions() =>
        (Options.Create(new KnowledgeIndexOptions { Enabled = true, Endpoint = "http://ai-service:8000", BearerToken = TestToken, TimeoutSeconds = 10 }),
         Options.Create(new AiOptions { Enabled = true, Endpoint = "http://ai-service:8000", BearerToken = TestToken, TimeoutSeconds = 5 }));

    [Fact]
    public void ComputeSnapshotHash_MatchesPythonLengthPrefixedUtf8Formula()
    {
        const string title = "Hướng dẫn VPN";
        const string content = "Bước 1: mở ứng dụng.";
        var titleBytes = Encoding.UTF8.GetBytes(title);
        var contentBytes = Encoding.UTF8.GetBytes(content);
        var expectedBytes = Encoding.ASCII.GetBytes($"{titleBytes.Length}:")
            .Concat(titleBytes)
            .Concat(Encoding.ASCII.GetBytes($"{contentBytes.Length}:"))
            .Concat(contentBytes)
            .ToArray();
        var expected = Convert.ToHexStringLower(SHA256.HashData(expectedBytes));

        KnowledgeIndexJob.ComputeSnapshotHash(title, content).Should().Be(expected);
    }

    [Fact]
    public async Task HttpEmbeddingService_QueryRetries503AndRejectsInvalidVector()
    {
        var calls = 0;
        var handler = new StubHandler(async req =>
        {
            calls++;
            if (calls == 1) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var requestId = body.GetProperty("requestId").GetGuid();
            var profileId = body.GetProperty("profileId").GetString()!;
            var payload = JsonSerializer.Serialize(new
            {
                requestId,
                profileId,
                model = "intfloat/multilingual-e5-small",
                dimensions = KnowledgeIndexJob.VectorDimensions,
                vector = UnitVector(3)
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var (ki, ai) = EnabledOptions();
        var sut = new HttpEmbeddingService(new HttpClient(handler), ki, ai, new RagCircuit(FixedClock()));

        var vector = await sut.GenerateEmbeddingAsync("Lỗi VPN");
        calls.Should().Be(2);
        vector.Should().HaveCount(KnowledgeIndexJob.VectorDimensions);
        vector[3].Should().Be(1.0f);

        var badHandler = new StubHandler(async req =>
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var payload = JsonSerializer.Serialize(new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                profileId = body.GetProperty("profileId").GetString(),
                model = "intfloat/multilingual-e5-small",
                dimensions = 3,
                vector = new[] { 1.0f, 0.0f, 0.0f }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var badSut = new HttpEmbeddingService(new HttpClient(badHandler), ki, ai, new RagCircuit(FixedClock()));
        await Assert.ThrowsAsync<RagUpstreamException>(() => badSut.GenerateEmbeddingAsync("Lỗi VPN"));
    }

    [Fact]
    public async Task HttpEmbeddingService_PrepareClassifies400PermanentAndValidatesPayload()
    {
        var snapshot = new KnowledgeArticleIndexSnapshotDto(
            Guid.NewGuid(), Guid.NewGuid(), 1, "Title", "Content long enough", FixedNow.UtcDateTime);
        var sourceHash = KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content);
        var (ki, ai) = EnabledOptions();

        var badReqSut = new HttpEmbeddingService(
            new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)))),
            ki, ai, new RagCircuit(FixedClock()));
        var badResult = await badReqSut.PrepareAsync(snapshot, sourceHash);
        badResult.Succeeded.Should().BeFalse();
        badResult.Retryable.Should().BeFalse();

        var okHandler = new StubHandler(async req =>
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var payload = JsonSerializer.Serialize(new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                articleId = snapshot.ArticleId,
                articleVersionId = snapshot.ArticleVersionId,
                versionNumber = snapshot.VersionNumber,
                sourceHash,
                profileId = KnowledgeIndexJob.DefaultProfileId,
                profileHash = new string('a', 64),
                chunks = new[]
                {
                    new
                    {
                        chunkId = new string('b', 64),
                        index = 0,
                        text = "Sample chunk text",
                        textHash = new string('c', 64),
                        headingPath = new[] { "VPN", "Troubleshooting" },
                        tokenCount = 5,
                        embedding = UnitVector(0)
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var okSut = new HttpEmbeddingService(new HttpClient(okHandler), ki, ai, new RagCircuit(FixedClock()));
        var okResult = await okSut.PrepareAsync(snapshot, sourceHash);
        okResult.Succeeded.Should().BeTrue();
        okResult.Index!.Chunks.Should().ContainSingle();
        okResult.Index.Chunks[0].Section.Should().Be("VPN > Troubleshooting");
    }

    [Fact]
    public async Task HttpRagSynthesizer_MapsAnsweredAndFallsBackToNoEvidenceOnFailure()
    {
        var articleId = Guid.NewGuid();
        var chunks = new[]
        {
            new RetrievedKnowledgeChunk(articleId, "VPN Guide", "Setup", "Restart client", 0.82, 2, FixedNow.UtcDateTime)
        };
        var (ki, ai) = EnabledOptions();

        var okHandler = new StubHandler(async req =>
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var payload = JsonSerializer.Serialize(new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                outcome = "Answered",
                answer = "Các hướng dẫn liên quan...",
                model = "extractive-v1",
                confidence = "High",
                score = 0.82,
                citations = new[]
                {
                    new
                    {
                        articleId,
                        title = "VPN Guide",
                        section = "Setup",
                        snippet = "Restart client",
                        score = 0.82,
                        version = 2,
                        publishedAt = FixedNow.UtcDateTime.ToString("O")
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var okSut = new HttpRagSynthesizer(new HttpClient(okHandler), ki, ai, new RagCircuit(FixedClock()), FixedClock());
        var view = await okSut.SynthesizeAsync("VPN down", "Cannot connect", chunks);
        view.Outcome.Should().Be("Answered");
        view.Confidence.Should().Be(ConfidenceBand.High);
        view.Citations.Should().ContainSingle(c => c.ArticleId == articleId && c.Version == 2);

        var failSut = new HttpRagSynthesizer(
            new HttpClient(new StubHandler(_ => throw new HttpRequestException("down"))),
            ki, ai, new RagCircuit(FixedClock()), FixedClock());
        var failure = await Assert.ThrowsAsync<RagUpstreamException>(() => failSut.SynthesizeAsync("VPN down", "Cannot connect", chunks));
        failure.Outcome.Should().Be("Unavailable");

        // Forged articleId outside retrieved chunks must be rejected (TRACE-B boundary).
        var forgedHandler = new StubHandler(async req =>
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var payload = JsonSerializer.Serialize(new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                outcome = "Answered",
                answer = "Injected",
                model = "extractive-v1",
                confidence = "High",
                score = 0.9,
                citations = new[]
                {
                    new
                    {
                        articleId = Guid.NewGuid(),
                        title = "Secret Article",
                        section = (string?)null,
                        snippet = "Leaked text",
                        score = 0.9,
                        version = 1,
                        publishedAt = FixedNow.UtcDateTime.ToString("O")
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var forgedSut = new HttpRagSynthesizer(new HttpClient(forgedHandler), ki, ai, new RagCircuit(FixedClock()), FixedClock());
        var forgedResult = await Assert.ThrowsAsync<RagUpstreamException>(() => forgedSut.SynthesizeAsync("VPN down", "Cannot connect", chunks));
        forgedResult.Outcome.Should().Be("Unavailable");

        // Out-of-range score (> 1.0) must be rejected.
        var badScoreHandler = new StubHandler(async req =>
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            var payload = JsonSerializer.Serialize(new
            {
                requestId = body.GetProperty("requestId").GetGuid(),
                outcome = "Answered",
                answer = "Bad score",
                model = "extractive-v1",
                confidence = "High",
                score = 9.9,
                citations = new[]
                {
                    new
                    {
                        articleId,
                        title = "VPN Guide",
                        section = "Setup",
                        snippet = "Restart client",
                        score = 9.9,
                        version = 2,
                        publishedAt = FixedNow.UtcDateTime.ToString("O")
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });
        var badScoreSut = new HttpRagSynthesizer(new HttpClient(badScoreHandler), ki, ai, new RagCircuit(FixedClock()), FixedClock());
        var badScore = await Assert.ThrowsAsync<RagUpstreamException>(() => badScoreSut.SynthesizeAsync("VPN down", "Cannot connect", chunks));
        badScore.Outcome.Should().Be("Unavailable");
    }

    [Fact]
    public async Task GetTicketRagSuggestions_ReturnsAnsweredAndHandlesOutOfScopeAndFallbacks()
    {
        var ticketId = Guid.NewGuid();
        var actorId = Guid.NewGuid().ToString();
        var agent = Mock.Of<ICurrentUser>(u => u.IsAuthenticated && u.UserId == actorId && u.IsInRole(RoleNames.Agent));
        var bridge = new Mock<ITicketTriageBridge>();
        bridge.Setup(b => b.GetSnapshotAsync(ticketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketTriageSnapshotDto(ticketId, 1, "VPN", "Cannot connect", "VPN", Guid.NewGuid(), CanTriage: true));

        var embedding = new Mock<IEmbeddingService>();
        embedding.Setup(e => e.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(UnitVector(0));

        var retrieved = new[]
        {
            new RetrievedKnowledgeChunk(Guid.NewGuid(), "VPN Guide", null, "Reset profile", 0.77, 1, FixedNow.UtcDateTime)
        };
        var search = new Mock<IKnowledgeVectorSearch>();
        search.Setup(s => s.SearchPublishedAsync(It.IsAny<float[]>(), KnowledgeIndexJob.DefaultProfileId, 5, 0.35, It.IsAny<CancellationToken>()))
            .ReturnsAsync(retrieved);

        var expected = new RagSuggestionView("Answered", "Answer", [new RagCitationDto(retrieved[0].ArticleId, "VPN Guide", null, "Reset profile", 0.77, 1, FixedNow.UtcDateTime)], "extractive-v1", ConfidenceBand.High, 0.77, FixedNow.UtcDateTime);
        var synth = new Mock<IRagSynthesizer>();
        synth.Setup(s => s.SynthesizeAsync("VPN", "Cannot connect", retrieved, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var client = Mock.Of<IKnowledgeIndexClient>(c => c.IsEnabled && c.ProfileId == KnowledgeIndexJob.DefaultProfileId);
        var sut = new GetTicketRagSuggestionsUseCase(bridge.Object, embedding.Object, search.Object, synth.Object, client, agent, FixedClock());

        var result = await sut.ExecuteAsync(ticketId);
        result.Outcome.Should().Be("Answered");
        result.Citations.Should().ContainSingle();

        // Out-of-scope Agent denied
        bridge.Setup(b => b.GetSnapshotAsync(ticketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketTriageSnapshotDto(ticketId, 1, "VPN", "Cannot connect", "VPN", Guid.NewGuid(), CanTriage: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.ExecuteAsync(ticketId));

        // Empty embedding -> NoEvidence
        bridge.Setup(b => b.GetSnapshotAsync(ticketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketTriageSnapshotDto(ticketId, 1, "VPN", "Cannot connect", "VPN", Guid.NewGuid(), CanTriage: true));
        embedding.Setup(e => e.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        (await sut.ExecuteAsync(ticketId)).Outcome.Should().Be("NoEvidence");
    }

    [Fact]
    public async Task GetTicketRagSuggestions_NormalizesAndTruncatesLongEmbeddingQueryAndMapsFallbackOutcomes()
    {
        var ticketId = Guid.NewGuid();
        var title = "Ｔｉｔｌｅ " + "A".PadRight(70, 'A');
        var description = "Description begins here. " + "B".PadRight(1100, 'B');
        var bridge = new Mock<ITicketTriageBridge>();
        bridge.Setup(value => value.GetSnapshotAsync(ticketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TicketTriageSnapshotDto(ticketId, 1, title, description, "HW", Guid.NewGuid(), true));
        var embedding = new Mock<IEmbeddingService>();
        embedding.Setup(value => value.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitVector());
        var search = new Mock<IKnowledgeVectorSearch>();
        search.Setup(value => value.SearchPublishedAsync(It.IsAny<float[]>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<double>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>()))
            .ReturnsAsync(Array.Empty<RetrievedKnowledgeChunk>());
        var synth = new Mock<IRagSynthesizer>();
        var indexClient = Mock.Of<IKnowledgeIndexClient>(value => value.IsEnabled && value.ProfileId == KnowledgeIndexJob.DefaultProfileId);
        var actorId = Guid.NewGuid().ToString();
        var actor = Mock.Of<ICurrentUser>(value => value.IsAuthenticated && value.UserId == actorId && value.IsInRole(RoleNames.Agent));
        var normalized = $"{title}\n\n{description}".Normalize(NormalizationForm.FormKC);
        var sut = new GetTicketRagSuggestionsUseCase(bridge.Object, embedding.Object, search.Object, synth.Object, indexClient, actor, FixedClock());

        (await sut.ExecuteAsync(ticketId)).Outcome.Should().Be("NoEvidence");
        embedding.Verify(value => value.GenerateEmbeddingAsync(
            It.Is<string>(query => query.Length == 900 && query == normalized.Substring(0, 900) && query.StartsWith("Title ", StringComparison.Ordinal)),
            It.IsAny<CancellationToken>()), Times.Once);

        embedding.Setup(value => value.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RagUpstreamException("Timeout", "timeout"));
        var timeout = await Assert.ThrowsAsync<RagUpstreamException>(() => sut.ExecuteAsync(ticketId));
        timeout.Outcome.Should().Be("Timeout");
        timeout.Message.Should().Be("ai_timeout");

        embedding.Setup(value => value.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RagUpstreamException("Unavailable", "upstream_unavailable"));
        var unavailable = await Assert.ThrowsAsync<RagUpstreamException>(() => sut.ExecuteAsync(ticketId));
        unavailable.Outcome.Should().Be("Unavailable");
        unavailable.Message.Should().Be("ai_unavailable");

        embedding.Setup(value => value.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        (await sut.ExecuteAsync(ticketId)).Outcome.Should().Be("NoEvidence");
    }

    [Fact]
    public async Task AiHttpClients_ReadRetryAfter_AddJitter_AndRetryOnlyOnce()
    {
        static HttpResponseMessage RetryResponse(HttpStatusCode status, TimeSpan? retryAfter = null)
        {
            var response = new HttpResponseMessage(status);
            if (retryAfter.HasValue) response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter.Value);
            return response;
        }

        var (ki, ai) = EnabledOptions();
        async Task<long> CheckTwoAttemptsAsync(Func<HttpClient, int[], Task> invoke)
        {
            var calls = new[] { 0 };
            var handler = new StubHandler(_ =>
            {
                calls[0]++;
                return Task.FromResult(calls[0] == 1
                    ? RetryResponse(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(1))
                    : RetryResponse(HttpStatusCode.BadRequest));
            });
            var watch = Stopwatch.StartNew();
            await invoke(new HttpClient(handler), calls);
            watch.Stop();
            calls[0].Should().Be(2);
            watch.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(950);
            return watch.ElapsedMilliseconds;
        }

        AiRetryDelay.GetDelay(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 10)
            .Should().Be(TimeSpan.FromMilliseconds(1_010));
        AiRetryDelay.GetDelay(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 50)
            .Should().Be(TimeSpan.FromMilliseconds(1_050));

        await CheckTwoAttemptsAsync(async (http, _) =>
        {
            var service = new HttpEmbeddingService(http, ki, ai, new RagCircuit(FixedClock()));
            var failure = await Assert.ThrowsAsync<RagUpstreamException>(() => service.GenerateEmbeddingAsync("query"));
            failure.Outcome.Should().Be("Unavailable");
        });

        await CheckTwoAttemptsAsync(async (http, _) =>
        {
            var service = new HttpTicketClassificationService(http, ai, new ClassificationCircuit(FixedClock()));
            var result = await service.ClassifyAsync(new TriageRequest
            {
                TicketId = Guid.NewGuid(), TicketRevision = 1, Title = "Title", Description = "Description"
            });
            result.Outcome.Should().Be(TriageOutcome.Unavailable);
        });

        await CheckTwoAttemptsAsync(async (http, _) =>
        {
            var chunks = new[] { new RetrievedKnowledgeChunk(Guid.NewGuid(), "Title", null, "Text", 0.8, 1, FixedNow.UtcDateTime) };
            var service = new HttpRagSynthesizer(http, ki, ai, new RagCircuit(FixedClock()), FixedClock());
            var failure = await Assert.ThrowsAsync<RagUpstreamException>(() => service.SynthesizeAsync("Title", "Description", chunks));
            failure.Outcome.Should().Be("Unavailable");
        });

        using var beyondBudgetResponse = RetryResponse(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Task.Run(() => AiRetryDelay.WaitAsync(
            beyondBudgetResponse, DateTimeOffset.UtcNow.AddMilliseconds(50), CancellationToken.None)));

        Assert.Throws<OperationCanceledException>(() => AiRetryDelay.GetDelay(TimeSpan.MaxValue, TimeSpan.FromSeconds(1)));
        Assert.Throws<OperationCanceledException>(() => AiRetryDelay.GetDelay(TimeSpan.FromSeconds(922337203685), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task ProcessKnowledgeIndexJobs_HandlesSuccessSupersededAndRetryableFailure()
    {
        var snapshot = new KnowledgeArticleIndexSnapshotDto(
            Guid.NewGuid(), Guid.NewGuid(), 1, "Title", "Content long enough", FixedNow.UtcDateTime);
        var job = KnowledgeIndexJob.CreatePending(
            snapshot.ArticleId, snapshot.ArticleVersionId, 1, KnowledgeIndexJob.DefaultProfileId,
            KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content), FixedNow.UtcDateTime);

        var bridge = new Mock<IKnowledgeIndexBridge>();
        bridge.Setup(b => b.GetPublishedVersionAsync(snapshot.ArticleId, snapshot.ArticleVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((KnowledgeArticleIndexSnapshotDto?)null);

        var store = new Mock<IKnowledgeIndexStore>();
        store.Setup(s => s.EnqueueMissingPublishedAsync(KnowledgeIndexJob.DefaultProfileId, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        store.SetupSequence(s => s.ClaimNextAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(job)
            .ReturnsAsync((KnowledgeIndexJob?)null);

        var client = new Mock<IKnowledgeIndexClient>();
        client.SetupGet(c => c.IsEnabled).Returns(true);
        client.SetupGet(c => c.ProfileId).Returns(KnowledgeIndexJob.DefaultProfileId);

        var sut = new ProcessKnowledgeIndexJobsUseCase(bridge.Object, store.Object, client.Object, FixedClock());
        var supersededResult = await sut.RunBatchAsync(maxJobs: 5);
        supersededResult.SupersededCount.Should().Be(1);
        store.Verify(s => s.MarkSupersededAsync(job, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);

        bridge.Setup(b => b.GetPublishedVersionAsync(snapshot.ArticleId, snapshot.ArticleVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);
        store.SetupSequence(s => s.ClaimNextAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(job)
            .ReturnsAsync((KnowledgeIndexJob?)null);
        client.Setup(c => c.PrepareAsync(snapshot, job.SourceHash, It.IsAny<CancellationToken>()))
            .ReturnsAsync(KnowledgeIndexPrepareResult.Failure(retryable: true, "http_503"));

        var failResult = await sut.RunBatchAsync(maxJobs: 5);
        failResult.FailedCount.Should().Be(1);
        store.Verify(s => s.FailAsync(job, It.IsAny<DateTime>(), true, "http_503", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessKnowledgeIndexJobs_ProfileHashMismatchFailsJobWithoutRetrying()
    {
        var snapshot = new KnowledgeArticleIndexSnapshotDto(Guid.NewGuid(), Guid.NewGuid(), 1, "Title", "Content long enough", FixedNow.UtcDateTime);
        var job = KnowledgeIndexJob.CreatePending(snapshot.ArticleId, snapshot.ArticleVersionId, 1,
            KnowledgeIndexJob.DefaultProfileId, KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content), FixedNow.UtcDateTime);
        var prepared = new PreparedKnowledgeIndex(snapshot.ArticleId, snapshot.ArticleVersionId, 1, job.SourceHash,
            KnowledgeIndexJob.DefaultProfileId, new string('b', 64), []);
        var bridge = new Mock<IKnowledgeIndexBridge>();
        bridge.Setup(b => b.GetPublishedVersionAsync(snapshot.ArticleId, snapshot.ArticleVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);
        var store = new Mock<IKnowledgeIndexStore>();
        store.Setup(s => s.EnqueueMissingPublishedAsync(KnowledgeIndexJob.DefaultProfileId, 50, It.IsAny<CancellationToken>(), It.IsAny<string>()))
            .ReturnsAsync(0);
        store.SetupSequence(s => s.ClaimNextAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(job).ReturnsAsync((KnowledgeIndexJob?)null);
        var client = new Mock<IKnowledgeIndexClient>();
        client.SetupGet(c => c.IsEnabled).Returns(true);
        client.SetupGet(c => c.ProfileId).Returns(KnowledgeIndexJob.DefaultProfileId);
        client.SetupGet(c => c.ProfileHash).Returns(new string('a', 64));
        client.Setup(c => c.PrepareAsync(snapshot, job.SourceHash, It.IsAny<CancellationToken>()))
            .ReturnsAsync(KnowledgeIndexPrepareResult.Success(prepared));

        var result = await new ProcessKnowledgeIndexJobsUseCase(bridge.Object, store.Object, client.Object, FixedClock()).RunBatchAsync();

        result.FailedCount.Should().Be(1);
        store.Verify(s => s.FailAsync(job, It.IsAny<DateTime>(), false, "profile_hash_mismatch", It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(s => s.CompleteWithChunksAsync(It.IsAny<KnowledgeIndexJob>(), It.IsAny<PreparedKnowledgeIndex>(),
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}
