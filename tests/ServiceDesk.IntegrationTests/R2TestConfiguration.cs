using ServiceDesk.Platform.Options;

namespace ServiceDesk.IntegrationTests;

internal static class R2TestConfiguration
{
    internal const string EndpointVariable = "R2_TEST__Endpoint";
    internal const string AccessKeyIdVariable = "R2_TEST__AccessKeyId";
    internal const string SecretAccessKeyVariable = "R2_TEST__SecretAccessKey";
    internal const string BucketVariable = "R2_TEST__Bucket";

    private static readonly string[] RequiredVariables =
    [
        EndpointVariable,
        AccessKeyIdVariable,
        SecretAccessKeyVariable,
        BucketVariable
    ];

    internal static R2Options LoadFromEnvironment(Func<string, string?>? getEnvironmentVariable = null)
    {
        var reader = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var missingOrPlaceholder = new List<string>();

        foreach (var name in RequiredVariables)
        {
            var raw = reader(name)?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.Contains("SET_LOCALLY", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
            {
                missingOrPlaceholder.Add(name);
            }
            else
            {
                values[name] = raw;
            }
        }

        if (missingOrPlaceholder.Count > 0)
        {
            throw new InvalidOperationException(
                $"Thiếu hoặc chưa cấu hình biến môi trường R2 test: {string.Join(", ", missingOrPlaceholder)}. " +
                "Không tự fallback sang R2__* của ứng dụng.");
        }

        var options = new R2Options
        {
            Endpoint = values[EndpointVariable],
            AccessKeyId = values[AccessKeyIdVariable],
            SecretAccessKey = values[SecretAccessKeyVariable],
            Bucket = values[BucketVariable],
            UploadExpirySeconds = 900,
            DownloadExpirySeconds = 300
        };

        if (!options.IsConfigured ||
            !options.IsValid() ||
            !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"Cấu hình {EndpointVariable} không hợp lệ: phải là origin HTTPS hợp lệ không chứa userinfo, path, query hoặc fragment.");
        }

        options.Endpoint = options.Endpoint.TrimEnd('/');
        return options;
    }
}
