using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Application.Rag;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class RagSuggestionsHttpTests(RagSuggestionsHttpTests.RagFactory factory) : IClassFixture<RagSuggestionsHttpTests.RagFactory>
{
    [Fact]
    public async Task RagSuggestions_MapsNoEvidenceTimeoutAndUnavailableToWireContract()
    {
        var user = await CreateAgentAsync();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        var path = $"/api/tickets/{Guid.NewGuid()}/rag-suggestions";

        factory.Suggestions.Failure = new RagUpstreamException("Timeout", "ai_timeout");
        using var timeout = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.GatewayTimeout, timeout.StatusCode);
        Assert.Equal("application/problem+json", timeout.Content.Headers.ContentType?.MediaType);
        using (var timeoutProblem = JsonDocument.Parse(await timeout.Content.ReadAsStringAsync()))
            Assert.Equal("ai_timeout", timeoutProblem.RootElement.GetProperty("code").GetString());

        factory.Suggestions.Failure = new RagUpstreamException("Unavailable", "ai_unavailable");
        using var unavailable = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        using (var unavailableProblem = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync()))
            Assert.Equal("ai_unavailable", unavailableProblem.RootElement.GetProperty("code").GetString());

        factory.Suggestions.Failure = null;
        using var noEvidence = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, noEvidence.StatusCode);
        var view = await noEvidence.Content.ReadFromJsonAsync<RagSuggestionView>();
        Assert.Equal("NoEvidence", view?.Outcome);
    }

    private async Task<(string Id, string Token)> CreateAgentAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
        var user = (await accounts.CreateRequesterAsync($"rag-http-{Guid.NewGuid():N}@test.invalid", "Test@1234", null, default)).User!;
        Assert.True((await scope.ServiceProvider.GetRequiredService<IUserAdminGateway>()
            .AssignRolesAsync(user.UserId, [RoleNames.Agent], DateTime.UtcNow, default)).Succeeded);
        user = (await scope.ServiceProvider.GetRequiredService<IUserProfileGateway>().FindByIdAsync(user.UserId, default))!;
        return (user.UserId, scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>().GenerateToken(user));
    }

    public sealed class RagFactory : ServiceDeskWebApplicationFactory
    {
        public FakeRagSuggestions Suggestions { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IGetTicketRagSuggestions>();
                services.AddSingleton<IGetTicketRagSuggestions>(Suggestions);
            });
        }
    }

    public sealed class FakeRagSuggestions : IGetTicketRagSuggestions
    {
        public RagUpstreamException? Failure { get; set; }

        public Task<RagSuggestionView> ExecuteAsync(Guid ticketId, CancellationToken cancellationToken = default)
        {
            if (Failure is not null) throw Failure;
            return Task.FromResult(new RagSuggestionView("NoEvidence", null, [], null, null, null, DateTime.UtcNow));
        }
    }
}
