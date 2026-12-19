using System.Net;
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
        (await badSut.GenerateEmbeddingAsync("Lỗi VPN")).Should().BeEmpty();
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
        var fallback = await failSut.SynthesizeAsync("VPN down", "Cannot connect", chunks);
        fallback.Outcome.Should().Be("NoEvidence");
        fallback.Citations.Should().BeEmpty();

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
        var forgedResult = await forgedSut.SynthesizeAsync("VPN down", "Cannot connect", chunks);
        forgedResult.Outcome.Should().Be("NoEvidence");
        forgedResult.Citations.Should().BeEmpty();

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
        (await badScoreSut.SynthesizeAsync("VPN down", "Cannot connect", chunks)).Outcome.Should().Be("NoEvidence");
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

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}
