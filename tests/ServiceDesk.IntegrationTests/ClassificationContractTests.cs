using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.AIAssistance.Application.Triage;
using ServiceDesk.Modules.AIAssistance.Infrastructure;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Contracts.V1;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;
namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class ClassificationContractTests
{
    private static ClassificationRequest Request() => ClassificationContractMapper.ToRequest(new TriageRequest
        { TicketId = Guid.NewGuid(), TicketRevision = 1, Title = "VPN issue", Description = "Cannot connect" }, Guid.NewGuid());
    private static ClassificationResponse Response(ClassificationRequest r, string field = "category", string value = "NET", double? score = .8) =>
        new(r.RequestId, r.TicketId, r.TicketRevision, r.InputHash, [new(field, value, score)]);

    [Fact]
    public async Task FakeAdapter_UsesValidatedContractWithoutNetwork()
    {
        var request = Request();
        ITicketClassificationService fake = new FakeAdapter();
        var result = await fake.ClassifyAsync(new TriageRequest { TicketId = request.TicketId, TicketRevision = 1, Title = request.Title, Description = request.Description });
        Assert.Equal(TriageOutcome.Success, result.Outcome);
        Assert.Null(result.CategoryScore);
    }

    [Theory]
    [InlineData("category", "999")] [InlineData("category", "1")] [InlineData("category", "UNKNOWN")]
    [InlineData("impact", "Critical")] [InlineData("urgency", "0")] [InlineData("status", "Closed")]
    [InlineData("priority", "High")] [InlineData("roles", "Admin")]
    public void UnknownOrPrivilegedSuggestion_IsRejected(string field, string value)
    {
        var request = Request();
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.Map(request, Response(request, field, value)).Outcome);
    }

    [Theory]
    [InlineData(-.1)] [InlineData(1.1)] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)]
    public void InvalidScore_IsRejected(double score)
    {
        var request = Request();
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.Map(request, Response(request, score: score)).Outcome);
    }

    [Theory]
    [InlineData("request")] [InlineData("ticket")] [InlineData("revision")] [InlineData("hash")]
    public void StaleOrUnrelatedResult_IsRejected(string field)
    {
        var request = Request(); var response = Response(request);
        response = field switch
        {
            "request" => response with { RequestId = Guid.NewGuid() },
            "ticket" => response with { TicketId = Guid.NewGuid() },
            "revision" => response with { TicketRevision = 99 },
            _ => response with { InputHash = "wrong" }
        };
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.Map(request, response).Outcome);
    }

    [Fact]
    public void UnexpectedActionAndMissingFields_AreRejected()
    {
        var request = Request();
        var json = JsonSerializer.Serialize(Response(request), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(TriageOutcome.Success, ClassificationContractMapper.FromJson(request, json).Outcome);
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.FromJson(request, json[..^1] + ",\"actions\":[\"close\"]}").Outcome);
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.FromJson(request, "{}").Outcome);
    }

    [Fact]
    public void SecurityCategory_RemainsManualAndDuplicateFieldsAreRejected()
    {
        var request = Request(); var response = Response(request, value: "SEC");
        Assert.True(ClassificationContractMapper.Map(request, response).RequiresManualTriage);
        Assert.Equal(TriageOutcome.InvalidResponse, ClassificationContractMapper.Map(request, response with
            { Suggestions = [response.Suggestions[0], response.Suggestions[0]] }).Outcome);
    }

    [Fact]
    public async Task ClassifyDraftThroughHttpServiceAllowsEmptyTicketId()
    {
        var handler = new DraftEchoHandler();
        using var http = new HttpClient(handler);
        var options = Options.Create(new AiOptions
        {
            Enabled = true,
            Endpoint = "http://ai-service.test",
            BearerToken = new string('x', 32),
            TimeoutSeconds = 5
        });
        var service = new HttpTicketClassificationService(http, options, new ClassificationCircuit(new StubClock()));
        var useCase = new ClassifyDraftUseCase(new StubCurrentUser(), service);

        var result = await useCase.ExecuteAsync(new ClassifyDraftCommand("VPN issue", "Cannot connect to VPN"));

        Assert.Equal(TriageOutcome.Success, result.Outcome);
        Assert.Equal(TicketCategory.VPN, result.SuggestedCategory);
        Assert.True(handler.SawEmptyTicketId);
    }

    [Fact]
    public void NonDraftWithEmptyTicketIdIsStillRejected()
    {
        Assert.Throws<ArgumentException>(() => ClassificationContractMapper.ToRequest(
            new TriageRequest { TicketId = Guid.Empty, TicketRevision = 0, Title = "t", Description = "d" },
            Guid.NewGuid()));
    }

    [Theory]
    [InlineData(AiClassifierProfile.Rule, "rule")]
    [InlineData(AiClassifierProfile.Ml, "ml")]
    public async Task ExplicitClassifierProfile_UsesDedicatedCredentialAndHeader(
        AiClassifierProfile profile, string expectedHeader)
    {
        const string defaultToken = "default-production-token-012345678901";
        const string profileToken = "private-profile-token-0123456789012345";
        var handler = new ProfileEchoHandler();
        using var http = new HttpClient(handler);
        var options = Options.Create(new AiOptions
        {
            Enabled = true,
            Endpoint = "http://ai-service.test",
            BearerToken = defaultToken,
            ProfileBearerToken = profileToken,
            TimeoutSeconds = 5
        });
        var service = new HttpTicketClassificationService(http, options, new ClassificationCircuit(new StubClock()));
        var useCase = new ClassifyDraftUseCase(new StubCurrentUser(), service);

        var result = await useCase.ExecuteAsync(
            new ClassifyDraftCommand("VPN issue", "Cannot connect to VPN", profile));

        Assert.Equal(TriageOutcome.Success, result.Outcome);
        Assert.Equal("Bearer " + profileToken, handler.Authorization);
        Assert.Equal(expectedHeader, handler.Profile);
    }

    [Fact]
    public void AiOptions_RejectsReusingDefaultCredentialForProfileSelection()
    {
        var token = new string('x', 40);
        Assert.False(new AiOptions
        {
            Enabled = true,
            Endpoint = "https://ai-service.test",
            BearerToken = token,
            ProfileBearerToken = token
        }.IsValid());
    }

    private sealed class ProfileEchoHandler : HttpMessageHandler
    {
        public string? Authorization { get; private set; }
        public string? Profile { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            Authorization = message.Headers.Authorization?.ToString();
            Profile = message.Headers.GetValues("X-SupportFlow-Classifier").Single();
            var payload = await message.Content!.ReadFromJsonAsync<ClassificationRequest>(cancellationToken);
            Assert.NotNull(payload);
            var response = new ClassificationResponse(payload.RequestId, payload.TicketId, payload.TicketRevision,
                payload.InputHash, [new("category", "VPN", 0.91)]);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
        }
    }

    private sealed class StubClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public string? UserId => "00000000-0000-0000-0000-000000000001";
        public bool IsAuthenticated => true;
        public IReadOnlyList<string> Roles { get; } = ["Requester"];
        public bool IsInRole(string role) => role == "Requester";
    }

    private sealed class DraftEchoHandler : HttpMessageHandler
    {
        public bool SawEmptyTicketId { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            var payload = await message.Content!.ReadFromJsonAsync<ClassificationRequest>(cancellationToken);
            Assert.NotNull(payload);
            Assert.Equal(Guid.Empty, payload.TicketId);
            Assert.Equal(0, payload.TicketRevision);
            SawEmptyTicketId = true;
            var response = new ClassificationResponse(payload.RequestId, payload.TicketId, payload.TicketRevision,
                payload.InputHash, [new("category", "VPN", 0.91)]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(response)
            };
        }
    }

    private sealed class FakeAdapter : ITicketClassificationService
    {
        public Task<TriageResult> ClassifyAsync(TriageRequest snapshot, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = ClassificationContractMapper.ToRequest(snapshot, Guid.NewGuid());
            return Task.FromResult(ClassificationContractMapper.Map(request, Response(request, score: null)));
        }
    }
}
