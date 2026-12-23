namespace ServiceDesk.Modules.Identity.Domain;

public sealed class MfaLoginChallenge
{
    private MfaLoginChallenge() { }

    public Guid Id { get; private set; }
    public string UserId { get; private set; } = string.Empty;
    public string TokenHash { get; private set; } = string.Empty;
    public int FailedAttempts { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? ConsumedAt { get; private set; }
    public bool IsBrowserSession { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public static MfaLoginChallenge Issue(string userId, string tokenHash, DateTime now, bool isBrowserSession) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, TokenHash = tokenHash, CreatedAt = now,
        ExpiresAt = now.AddMinutes(5), IsBrowserSession = isBrowserSession
    };

    public bool IsUsable(DateTime now) => ConsumedAt is null && ExpiresAt > now && FailedAttempts < 5;
    public void MarkFailed() => FailedAttempts++;
    public void Consume(DateTime now) => ConsumedAt = now;
}
