using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Contracts.V1;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

internal sealed class HttpRagSynthesizer(
    HttpClient client,
    IOptions<KnowledgeIndexOptions> knowledgeOptions,
    IOptions<AiOptions> aiOptions,
    RagCircuit circuit,
    IClock clock) : IRagSynthesizer
{
    private const int MaxResponseBytes = 256 * 1024;

    public async Task<RagSuggestionView> SynthesizeAsync(
        string ticketTitle,
        string ticketDescription,
        IReadOnlyList<RetrievedKnowledgeChunk> retrievedChunks,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = knowledgeOptions.Value.Resolve(aiOptions.Value);
        var generatedAt = clock.UtcNow.UtcDateTime;
        if (!options.Enabled || retrievedChunks.Count == 0)
            return NoEvidence(generatedAt);

        if (circuit.IsOpen || !circuit.TryEnter()) throw new RagUpstreamException("Unavailable", "circuit_open");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(options.QueryTimeoutSeconds));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(options.QueryTimeoutSeconds);
        try
        {
            var request = KnowledgeRagContractMapper.ToSynthesizeRequest(
                ticketTitle, ticketDescription, retrievedChunks, Guid.NewGuid());
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(new Uri(options.Endpoint), "/v1/rag:synthesize"));
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BearerToken);
                message.Content = JsonContent.Create(request);

                using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                if (attempt == 0 && response.StatusCode is HttpStatusCode.BadGateway or
                    HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                {
                    await AiRetryDelay.WaitAsync(response, deadline, budget.Token);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    circuit.Record(false);
                    throw new RagUpstreamException(response.StatusCode == HttpStatusCode.GatewayTimeout ? "Timeout" : "Unavailable", $"http_{(int)response.StatusCode}");
                }

                var json = await HttpEmbeddingService.ReadBoundedJsonAsync(response, MaxResponseBytes, budget.Token);
                if (json is null)
                {
                    circuit.Record(false);
                    throw new RagUpstreamException("Unavailable", "invalid_response");
                }

                var view = KnowledgeRagContractMapper.ParseSynthesizeResponse(request, json, generatedAt);
                circuit.Record(view is not null);
                return view ?? throw new RagUpstreamException("Unavailable", "invalid_response");
            }

            circuit.Record(false);
            throw new RagUpstreamException("Unavailable", "upstream_unavailable");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            circuit.Record(false);
            throw new RagUpstreamException("Timeout", "timeout");
        }
        catch (HttpRequestException)
        {
            circuit.Record(false);
            throw new RagUpstreamException("Unavailable", "upstream_unavailable");
        }
        catch (IOException)
        {
            circuit.Record(false);
            throw new RagUpstreamException("Unavailable", "upstream_unavailable");
        }
        finally
        {
            circuit.Exit();
        }
    }

    internal static RagSuggestionView NoEvidence(DateTime generatedAt) =>
        new("NoEvidence", null, [], null, null, null, generatedAt);
}

internal sealed class NoOpRagSynthesizer(IClock clock) : IRagSynthesizer
{
    public Task<RagSuggestionView> SynthesizeAsync(
        string ticketTitle,
        string ticketDescription,
        IReadOnlyList<RetrievedKnowledgeChunk> retrievedChunks,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(HttpRagSynthesizer.NoEvidence(clock.UtcNow.UtcDateTime));
    }
}
