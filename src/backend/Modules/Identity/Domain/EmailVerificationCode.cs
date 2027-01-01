namespace ServiceDesk.Modules.Identity.Domain;

public sealed class EmailVerificationCode
{
    public const int PendingCapacity = 4096;
    private EmailVerificationCode() { }

    public Guid Id { get; private set; }
    public string? UserId { get; private set; }
    public string TargetEmail { get; private set; } = string.Empty;
    public string? CodeHash { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UsedAt { get; private set; }
    public int FailedAttempts { get; private set; }
    public string? ProtectedCode { get; private set; }
    public int DeliveryAttempts { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTime? LeaseUntil { get; private set; }
    public DateTime? DeliveredAt { get; private set; }
    public string? DeliveryFailureCode { get; private set; }

    public static EmailVerificationCode Request(string normalizedEmail, Guid id, DateTime now) => new()
    {
        Id = id, TargetEmail = normalizedEmail,
        CreatedAt = now, ExpiresAt = now.AddMinutes(15), NextAttemptAt = now
    };

    public bool IsUsable(DateTime now) => UserId is not null && CodeHash is not null &&
        UsedAt is null && ExpiresAt > now && FailedAttempts < 5;
    public void MarkFailed() => FailedAttempts++;
    public void PrepareForDelivery(string userId, string codeHash, string protectedCode)
    {
        UserId = userId;
        CodeHash = codeHash;
        ProtectedCode = protectedCode;
    }
    public void MarkUsed(DateTime now)
    {
        UsedAt = now;
        ProtectedCode = null;
        LeaseId = null;
        LeaseUntil = null;
    }
}
