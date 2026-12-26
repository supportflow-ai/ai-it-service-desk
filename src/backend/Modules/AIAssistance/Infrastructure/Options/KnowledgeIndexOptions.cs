using ServiceDesk.Modules.AIAssistance.Domain;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure.Options;

/// <summary>
/// Cấu hình kết nối chỉ mục Knowledge/RAG tới ai-service.
/// Khi <see cref="Enabled"/> để trống, tự động dùng theo <see cref="AiOptions.Enabled"/>.
/// </summary>
public sealed class KnowledgeIndexOptions
{
    public const string SectionName = "KnowledgeIndex";
    public bool? Enabled { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string BearerToken { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
    public string ProfileId { get; set; } = KnowledgeIndexJob.DefaultProfileId;
    public string? ProfileHash { get; set; }

    public EffectiveRagOptions Resolve(AiOptions ai)
    {
        ArgumentNullException.ThrowIfNull(ai);
        var enabled = Enabled ?? ai.Enabled;
        var endpoint = string.IsNullOrWhiteSpace(Endpoint) ? ai.Endpoint : Endpoint;
        var bearerToken = string.IsNullOrWhiteSpace(BearerToken) ? ai.BearerToken : BearerToken;
        var queryTimeout = Math.Clamp(ai.TimeoutSeconds is >= 1 and <= 30 ? ai.TimeoutSeconds : 5, 1, 30);
        var profileId = string.IsNullOrWhiteSpace(ProfileId) ? KnowledgeIndexJob.DefaultProfileId : ProfileId.Trim();
        var profileHash = string.IsNullOrWhiteSpace(ProfileHash) ? null : ProfileHash.Trim().ToLowerInvariant();
        return new EffectiveRagOptions(enabled, endpoint, bearerToken, TimeoutSeconds, queryTimeout, profileId, profileHash);
    }

    public bool IsValid(AiOptions ai)
    {
        ArgumentNullException.ThrowIfNull(ai);
        if (TimeoutSeconds is < 1 or > 120) return false;
        if (string.IsNullOrWhiteSpace(ProfileId) || ProfileId.Trim().Length > 100) return false;
        if (!string.IsNullOrWhiteSpace(ProfileHash))
        {
            var trimmed = ProfileHash.Trim();
            if (trimmed.Length != 64 || !trimmed.All(Uri.IsHexDigit)) return false;
        }

        var effective = Resolve(ai);
        if (!effective.Enabled) return true;

        return Uri.TryCreate(effective.Endpoint, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" &&
            uri.AbsolutePath == "/" &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment) &&
            effective.BearerToken.Length >= 32 &&
            !effective.BearerToken.Any(char.IsWhiteSpace);
    }
}

public sealed record EffectiveRagOptions(
    bool Enabled,
    string Endpoint,
    string BearerToken,
    int PrepareTimeoutSeconds,
    int QueryTimeoutSeconds,
    string ProfileId,
    string? ProfileHash = null);
