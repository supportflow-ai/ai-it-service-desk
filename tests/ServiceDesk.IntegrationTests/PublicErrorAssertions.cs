using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace ServiceDesk.IntegrationTests;

internal static class PublicErrorAssertions
{
    public static async Task EquivalentAsync(int status, params HttpResponseMessage[] responses)
    {
        var traces = new HashSet<string>();
        JsonObject? expected = null;
        foreach (var response in responses)
        {
            var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal($"http_{status}", body["code"]!.ToString());
            Assert.Equal(status, body["status"]!.GetValue<int>());
            var trace = body["traceId"]!.ToString();
            Assert.False(string.IsNullOrWhiteSpace(trace));
            Assert.True(traces.Add(trace));
            body.Remove("traceId");
            expected ??= body;
            Assert.True(JsonNode.DeepEquals(expected, body));
        }
    }
}
