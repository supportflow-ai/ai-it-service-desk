using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Contracts.V1;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.Knowledge.Application.Contracts;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

internal sealed class HttpEmbeddingService(
    HttpClient client,
    IOptions<KnowledgeIndexOptions> knowledgeOptions,
    IOptions<AiOptions> aiOptions,
    RagCircuit circuit) : IEmbeddingService, IKnowledgeIndexClient
{
    private const int MaxQueryResponseBytes = 256 * 1024;
    private const int MaxPrepareResponseBytes = 8 * 1024 * 1024;

    private EffectiveRagOptions Effective => knowledgeOptions.Value.Resolve(aiOptions.Value);

    public bool IsEnabled => Effective.Enabled;
    public string ProfileId => Effective.ProfileId;
    public string? ProfileHash => Effective.ProfileHash;

    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = Effective;
        if (!options.Enabled || string.IsNullOrWhiteSpace(text))
            return [];

        if (circuit.IsOpen || !circuit.TryEnter()) throw new RagUpstreamException("Unavailable", "circuit_open");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(options.QueryTimeoutSeconds));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(options.QueryTimeoutSeconds);
        try
        {
            var request = KnowledgeRagContractMapper.ToEmbeddingQueryRequest(text, options.ProfileId, Guid.NewGuid());
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(new Uri(options.Endpoint), "/v1/embeddings:query"));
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

                var json = await ReadBoundedJsonAsync(response, MaxQueryResponseBytes, budget.Token);
                if (json is null)
                {
                    circuit.Record(false);
                    throw new RagUpstreamException("Unavailable", "invalid_response");
                }

                var vector = KnowledgeRagContractMapper.ParseEmbeddingQueryResponse(request, json);
                circuit.Record(vector is not null);
                return vector ?? throw new RagUpstreamException("Unavailable", "invalid_embedding");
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

    public async Task<KnowledgeIndexPrepareResult> PrepareAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string sourceHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = Effective;
        if (!options.Enabled)
            return KnowledgeIndexPrepareResult.Failure(retryable: true, "embedding_disabled");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(options.PrepareTimeoutSeconds));
        try
        {
            var request = KnowledgeRagContractMapper.ToPrepareRequest(snapshot, sourceHash, options.ProfileId, Guid.NewGuid());
            using var message = new HttpRequestMessage(HttpMethod.Post,
                new Uri(new Uri(options.Endpoint), "/v1/knowledge-indexes:prepare"));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BearerToken);
            message.Content = JsonContent.Create(request);

            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var retryable = status == 429 || status >= 500;
                return KnowledgeIndexPrepareResult.Failure(retryable, $"http_{status}");
            }

            var json = await ReadBoundedJsonAsync(response, MaxPrepareResponseBytes, budget.Token);
            if (json is null)
                return KnowledgeIndexPrepareResult.Failure(retryable: false, "invalid_response_envelope");

            var prepared = KnowledgeRagContractMapper.ParsePrepareResponse(request, json);
            return prepared is not null
                ? KnowledgeIndexPrepareResult.Success(prepared)
                : KnowledgeIndexPrepareResult.Failure(retryable: false, "invalid_index_payload");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return KnowledgeIndexPrepareResult.Failure(retryable: true, "timeout");
        }
        catch (HttpRequestException)
        {
            return KnowledgeIndexPrepareResult.Failure(retryable: true, "transport_error");
        }
        catch (IOException)
        {
            return KnowledgeIndexPrepareResult.Failure(retryable: true, "io_error");
        }
    }

    internal static async Task<string?> ReadBoundedJsonAsync(
        HttpResponseMessage response,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > maxBytes ||
            response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (bytes.Length + read > maxBytes) return null;
            bytes.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}

internal sealed class NoOpKnowledgeIndexClient : IKnowledgeIndexClient
{
    public bool IsEnabled => false;
    public string ProfileId => KnowledgeIndexJob.DefaultProfileId;
    public string? ProfileHash => null;

    public Task<KnowledgeIndexPrepareResult> PrepareAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string sourceHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(KnowledgeIndexPrepareResult.Failure(retryable: true, "embedding_disabled"));
    }
}
