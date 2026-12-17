using System.Text.Json;
using System.Text.Json.Nodes;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class ApiContractTests
{
    [Theory]
    [InlineData("/api/diag/protected", 401)]
    public async Task StatusPagesProvidePublicMetadata(string path, int status)
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(status, (int)response.StatusCode);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal($"http_{status}", problem["code"]!.ToString());
        Assert.False(string.IsNullOrEmpty(problem["traceId"]?.ToString()));
        Assert.False(string.IsNullOrEmpty(problem["title"]?.ToString()));
    }

    [Fact]
    public async Task SyntheticWireExampleMatchesHttpSerializer()
    {
        await using var factory = new ContractFactory();
        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>();
        var example = new
        {
            Ticket = new TicketDto(Guid.Empty, "SD-001", "Example", "Synthetic", "NET", 1,
                new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Revision: 1),
            Bands = Enum.GetValues<ConfidenceBand>().ToDictionary(x => x.ToString(), x => x),
            Outcomes = Enum.GetValues<TriageOutcome>().ToDictionary(x => x.ToString(), x => x),
            Suggestions = Enum.GetValues<SuggestionType>().ToDictionary(x => x.ToString(), x => x),
            Decisions = Enum.GetValues<SuggestionDecision>().ToDictionary(x => x.ToString(), x => x),
            Actions = Enum.GetValues<TriageDecisionType>().ToDictionary(x => x.ToString(), x => x)
        };
        var actual = JsonSerializer.SerializeToNode(example, options.Value.SerializerOptions)!;
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../contracts/backend/synthetic.json");
        if (Environment.GetEnvironmentVariable("EXPORT_API_BASELINE") == "1")
            await File.WriteAllTextAsync(path, actual.ToJsonString(new() { WriteIndented = true }));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(await File.ReadAllTextAsync(path)), actual));
    }

    [Fact]
    public async Task SuccessResponsesDescribeTheirPayload()
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        foreach (var (path, methods) in document["paths"]!.AsObject())
        foreach (var (method, operation) in methods!.AsObject())
        foreach (var (code, response) in operation!["responses"]!.AsObject())
        {
            if (!code.StartsWith('2')) continue;
            var content = response!["content"]?.AsObject();
            if (code == "204")
            {
                Assert.True(content is null or { Count: 0 });
                continue;
            }
            Assert.True(content is { Count: > 0 }, $"{method} {path} {code}");
            foreach (var (mime, media) in content!)
            {
                if (!mime.Contains("json")) continue;
                var schema = media!["schema"]!.AsObject();
                Assert.NotEmpty(schema);
                if (schema["type"]?.ToString() == "array") Assert.NotEmpty(schema["items"]!.AsObject());
            }
        }
    }

    [Theory]
    [InlineData("/api/auth/register", "post", "201,400,429")]
    [InlineData("/api/auth/login", "post", "200,401,429")]
    [InlineData("/api/auth/refresh", "post", "200,401,429")]
    [InlineData("/api/auth/revoke", "post", "204,429")]
    [InlineData("/api/auth/reset-password", "post", "200,400,429")]
    [InlineData("/api/auth/change-password", "post", "200,400,401")]
    [InlineData("/api/auth/me", "get", "200,401,404")]
    public async Task IdentityDocumentsItsActualResponseCodes(string path, string method, string codes)
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        var responses = document["paths"]![path]![method]!["responses"]!.AsObject();
        foreach (var code in codes.Split(',')) Assert.True(responses.ContainsKey(code), $"{path} {code}");
        if (path is "/api/auth/register" or "/api/auth/revoke") Assert.False(responses.ContainsKey("200"));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 0)]
    [InlineData(true, -1)]
    [InlineData(true, 604801)]
    [InlineData(false, 0)]
    [InlineData(false, -1)]
    [InlineData(false, 604801)]
    public void InvalidAttachmentTtlFailsAtStartup(bool upload, int seconds)
    {
        using var factory = new ContractFactory();
        using var invalid = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.PostConfigure<ServiceDesk.Platform.Options.R2Options>(options =>
            {
                if (upload) options.UploadExpirySeconds = seconds;
                else options.DownloadExpirySeconds = seconds;
            })));
        Assert.ThrowsAny<Microsoft.Extensions.Options.OptionsValidationException>(() => invalid.CreateClient());
    }

[Fact]
    public async Task MinimumSupportedUploadTtlStartsSuccessfully()
    {
        await using var factory = new ContractFactory();
        await using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.PostConfigure<ServiceDesk.Platform.Options.R2Options>(options => options.UploadExpirySeconds = 2)));
        using var client = configured.CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task NullableSlaReferenceIsDocumentedAsNullable()
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        var properties = document["components"]!["schemas"]!["TicketDto"]!["properties"]!;
        var sla = properties["sla"]!;
        Assert.True(sla["nullable"]?.GetValue<bool>() == true);
        Assert.Equal("#/components/schemas/SlaSummaryDto", sla["allOf"]![0]!["$ref"]!.GetValue<string>());
        var allowedActions = properties["allowedActions"]!;
        Assert.True(allowedActions["nullable"]?.GetValue<bool>() == true);
        Assert.Equal("#/components/schemas/TicketAllowedActionsDto", allowedActions["allOf"]![0]!["$ref"]!.GetValue<string>());
    }

    [Fact]
    public async Task TriageReadDocumentsBothRequesterAndStaffShapes()
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        var schema = document["paths"]!["/api/tickets/{id}/triage"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!;
        // Requester là tập con trường của Agent: oneOf sẽ loại phản hồi hợp lệ khớp cả hai schema.
        Assert.NotNull(schema["anyOf"]);
        var variants = schema["anyOf"]!.AsArray().Select(s => s!["$ref"]!.GetValue<string>()).Order().ToArray();
        Assert.Equal(new[] { "#/components/schemas/AgentTriageView", "#/components/schemas/RequesterTriageView" }, variants);
    }

    [Fact]
    public async Task CsvExportDocumentsBinaryAttachmentAndBadRequestMedia()
    {
        var document = await ReadSwaggerAsync();
        var responses = document["paths"]!["/api/reports/export"]!["get"]!["responses"]!;
        var csv = responses["200"]!["content"]!["text/csv"]!["schema"]!;
        Assert.Equal("string", csv["type"]!.GetValue<string>());
        Assert.Equal("binary", csv["format"]!.GetValue<string>());
        Assert.Equal("string", responses["200"]!["headers"]!["Content-Disposition"]!["schema"]!["type"]!.GetValue<string>());
        Assert.Contains("UTF-8 có BOM", responses["200"]!["description"]!.GetValue<string>());

        var errors = responses["400"]!["content"]!;
        Assert.Equal("string", errors["application/json"]!["schema"]!["properties"]!["error"]!["type"]!.GetValue<string>());
        Assert.Equal("integer", errors["application/problem+json"]!["schema"]!["properties"]!["status"]!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("/api/users/{id}/status", "put", true)]
    [InlineData("/api/users/{id}/unlock", "post", false)]
    public async Task UserActionsDocumentActualResponseEnvelopes(string path, string verb, bool hasJsonBinding)
    {
        var document = await ReadSwaggerAsync();
        var responses = document["paths"]![path]![verb]!["responses"]!;
        var success = responses["200"]!["content"]!["application/json"]!["schema"]!;
        Assert.Equal("message", Assert.Single(success["required"]!.AsArray())!.GetValue<string>());
        Assert.Equal("string", success["properties"]!["message"]!["type"]!.GetValue<string>());

        var content = responses["400"]!["content"]!;
        var alternatives = content["application/json"]!["schema"]!["anyOf"]!.AsArray()
            .ToDictionary(schema => Assert.Single(schema!["required"]!.AsArray())!.GetValue<string>());
        Assert.Equal(new[] { "error", "errors" }, alternatives.Keys.Order().ToArray());
        Assert.Equal("string", alternatives["error"]!["properties"]!["error"]!["type"]!.GetValue<string>());
        var validationErrors = alternatives["errors"]!["properties"]!["errors"]!;
        Assert.Equal("array", validationErrors["type"]!.GetValue<string>());
        Assert.Equal("string", validationErrors["items"]!["type"]!.GetValue<string>());

        if (hasJsonBinding)
        {
            var problem = content["application/problem+json"]!["schema"]!;
            Assert.Equal("status", Assert.Single(problem["required"]!.AsArray())!.GetValue<string>());
            Assert.Equal("integer", problem["properties"]!["status"]!["type"]!.GetValue<string>());
        }
        else
        {
            Assert.Null(content["application/problem+json"]);
        }
    }

    [Fact]
    public async Task DraftClassificationRequiresBothStringsAndDocumentsLimitsAfterTrim()
    {
        var document = await ReadSwaggerAsync();
        var schema = document["components"]!["schemas"]!["ClassifyDraftRequest"]!;
        Assert.Equal(new[] { "description", "title" },
            schema["required"]!.AsArray().Select(name => name!.GetValue<string>()).Order().ToArray());

        foreach (var (name, limit) in new[] { ("title", "200"), ("description", "10000") })
        {
            var field = schema["properties"]![name]!;
            Assert.Equal("string", field["type"]!.GetValue<string>());
            Assert.False(field["nullable"]?.GetValue<bool>() ?? false);
            Assert.Null(field["maxLength"]);
            Assert.Contains($"{limit} ký tự sau Trim()", field["description"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task UserStatusRequiresIsActiveAndLeavesReasonOptional()
    {
        var document = await ReadSwaggerAsync();
        var schema = document["components"]!["schemas"]!["UpdateUserStatusRequest"]!;
        Assert.Equal("isActive", Assert.Single(schema["required"]!.AsArray())!.GetValue<string>());
        Assert.Equal("boolean", schema["properties"]!["isActive"]!["type"]!.GetValue<string>());
        Assert.True(schema["properties"]!["reason"]!["nullable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task RagDocumentsTheCurrentNoEvidenceResponse()
    {
        var document = await ReadSwaggerAsync();
        var operation = document["paths"]!["/api/tickets/{id}/rag-suggestions"]!["get"]!;
        var description = operation["description"]!.GetValue<string>();
        Assert.Contains("NoEvidence", description);
        Assert.Contains("answer null", description);
        Assert.Contains("citations rỗng", description);
    }

    [Fact]
    public async Task AttachmentDeleteDocumentsMetadataDeletionAndStorageLimit()
    {
        var document = await ReadSwaggerAsync();
        var operation = document["paths"]!["/api/tickets/{id}/attachments/{attachmentId}"]!["delete"]!;
        var description = operation["description"]!.GetValue<string>();
        Assert.Contains("204 xác nhận metadata", description);
        Assert.Contains("Object có thể còn", description);
        Assert.Contains("TTL", description);
        Assert.Null(operation["responses"]!["204"]!["content"]);
    }

    private static async Task<JsonNode> ReadSwaggerAsync()
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        return JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    [Fact]
    public async Task PublishedApiMatchesBaseline()
    {
        await using var factory = new ContractFactory();
        using var client = factory.CreateClient();
        var actual = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
        var assemblyDirectory = Path.GetDirectoryName(typeof(ApiContractTests).Assembly.Location)!;
        var path = Path.Combine(assemblyDirectory, "../../../../../contracts/backend/openapi-baseline.json");
        if (Environment.GetEnvironmentVariable("EXPORT_API_BASELINE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual.ToJsonString(new() { WriteIndented = true }));
        }
        var expected = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        foreach (var endpoint in expected["paths"]!.AsObject())
            Assert.True(JsonNode.DeepEquals(endpoint.Value, actual["paths"]![endpoint.Key]), endpoint.Key);
        foreach (var schema in expected["components"]!["schemas"]!.AsObject())
            Assert.True(JsonNode.DeepEquals(schema.Value, actual["components"]!["schemas"]![schema.Key]), schema.Key);

        // So sánh toàn bộ tài liệu để phát hiện cả API/schema mới bị bỏ sót
        // và thay đổi mô tả, cấu hình bảo mật hoặc các phần OpenAPI khác.
        Assert.True(JsonNode.DeepEquals(expected, actual),
            "Tài liệu OpenAPI thực tế khác bản chuẩn đã công bố. Hãy xem xét toàn bộ thay đổi hợp đồng trước khi cập nhật bản chuẩn.");
    }

    private sealed class ContractFactory : WebApplicationFactory<ServiceDesk.Api.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.AddTestOtpKey();
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                             d.ImplementationType?.Name == "PasswordResetQueueProcessor").ToArray())
                    services.Remove(descriptor);
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                foreach (var service in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                             d.ImplementationType?.Name == "IdentityDataSeeder").ToArray())
                    services.Remove(service);
            });
        }
    }
}
