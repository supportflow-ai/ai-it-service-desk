namespace ServiceDesk.Modules.Identity.Domain;

public sealed class UserMfaRecoveryCode
{
    private UserMfaRecoveryCode() { }

    public Guid Id { get; private set; }
    public string UserId { get; private set; } = string.Empty;
    public string CodeHash { get; private set; } = string.Empty;
    public DateTime? UsedAt { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public static UserMfaRecoveryCode Create(string userId, string codeHash, DateTime now) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, CodeHash = codeHash, CreatedAt = now
    };

    public void MarkUsed(DateTime now) => UsedAt = now;
}
