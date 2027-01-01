namespace ServiceDesk.Modules.Identity.Domain;

public sealed class SecurityAuditLog
{
    private SecurityAuditLog() { }

    public Guid Id { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string? ActorUserId { get; private set; }
    public string? TargetUserId { get; private set; }
    public string Outcome { get; private set; } = string.Empty;
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public string? DetailCode { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public static SecurityAuditLog Create(string eventType, string? actorUserId, string? targetUserId, string outcome,
        string? ipAddress, string? userAgent, string? detailCode, DateTime now) => new()
    {
        Id = Guid.NewGuid(), EventType = eventType, ActorUserId = actorUserId, TargetUserId = targetUserId,
        Outcome = outcome, IpAddress = Clean(ipAddress, 64), UserAgent = Clean(userAgent, 256), DetailCode = detailCode, CreatedAt = now
    };

    private static string? Clean(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var sanitized = new string(value.Where(character => !char.IsControl(character)).Take(maximumLength).ToArray()).Trim();
        return sanitized.Length == 0 ? null : sanitized;
    }
}
