using System.Security.Cryptography;
using System.Text;

namespace ServiceDesk.Modules.AIAssistance.Domain;

/// <summary>
/// Tác vụ nền lập chỉ mục vector cho một phiên bản bài viết Knowledge Base đã xuất bản.
/// </summary>
public sealed class KnowledgeIndexJob
{
    public const string DefaultProfileId = "kb-e5-small-384-v1";
    public const int VectorDimensions = 384;
    public const int MaxAttempts = 5;
    public const int LeaseSeconds = 180;

    public const string StatusPending = "Pending";
    public const string StatusRunning = "Running";
    public const string StatusSucceeded = "Succeeded";
    public const string StatusFailed = "Failed";
    public const string StatusSuperseded = "Superseded";

    private KnowledgeIndexJob() { }

    public Guid Id { get; private set; }
    public Guid ArticleId { get; private set; }
    public Guid ArticleVersionId { get; private set; }
    public int VersionNumber { get; private set; }
    public string ProfileId { get; private set; } = DefaultProfileId;
    public string? ProfileHash { get; private set; }
    public string SourceHash { get; private set; } = string.Empty;
    public string Status { get; private set; } = StatusPending;
    public int Attempts { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTime? LeaseUntil { get; private set; }
    public string? FailureCode { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    public static KnowledgeIndexJob CreatePending(
        Guid articleId,
        Guid articleVersionId,
        int versionNumber,
        string profileId,
        string sourceHash,
        DateTime now)
    {
        if (articleId == Guid.Empty) throw new ArgumentException("Article ID is required.", nameof(articleId));
        if (articleVersionId == Guid.Empty) throw new ArgumentException("Article version ID is required.", nameof(articleVersionId));
        if (versionNumber <= 0) throw new ArgumentException("Version number must be positive.", nameof(versionNumber));
        if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentException("Profile ID is required.", nameof(profileId));
        if (sourceHash.Length != 64) throw new ArgumentException("Source hash must be a 64-character SHA-256 hex string.", nameof(sourceHash));

        return new KnowledgeIndexJob
        {
            Id = Guid.NewGuid(),
            ArticleId = articleId,
            ArticleVersionId = articleVersionId,
            VersionNumber = versionNumber,
            ProfileId = profileId.Trim(),
            SourceHash = sourceHash,
            Status = StatusPending,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public static string ComputeSnapshotHash(string title, string content)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(content);

        var titleBytes = Encoding.UTF8.GetBytes(title);
        var contentBytes = Encoding.UTF8.GetBytes(content);
        var titlePrefix = Encoding.ASCII.GetBytes($"{titleBytes.Length}:");
        var contentPrefix = Encoding.ASCII.GetBytes($"{contentBytes.Length}:");
        var payload = new byte[titlePrefix.Length + titleBytes.Length + contentPrefix.Length + contentBytes.Length];

        var offset = 0;
        Buffer.BlockCopy(titlePrefix, 0, payload, offset, titlePrefix.Length);
        offset += titlePrefix.Length;
        Buffer.BlockCopy(titleBytes, 0, payload, offset, titleBytes.Length);
        offset += titleBytes.Length;
        Buffer.BlockCopy(contentPrefix, 0, payload, offset, contentPrefix.Length);
        offset += contentPrefix.Length;
        Buffer.BlockCopy(contentBytes, 0, payload, offset, contentBytes.Length);

        return Convert.ToHexStringLower(SHA256.HashData(payload));
    }
}
