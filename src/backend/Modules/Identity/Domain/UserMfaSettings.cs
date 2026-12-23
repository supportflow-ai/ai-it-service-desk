namespace ServiceDesk.Modules.Identity.Domain;

public sealed class UserMfaSettings
{
    private UserMfaSettings() { }

    public string UserId { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public string EncryptedSecret { get; private set; } = string.Empty;
    public long? LastUsedTimeStep { get; private set; }
    public DateTime? EnabledAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static UserMfaSettings Setup(string userId, string encryptedSecret, DateTime now) => new()
    {
        UserId = userId, EncryptedSecret = encryptedSecret, UpdatedAt = now
    };

    public void ResetSetup(string encryptedSecret, DateTime now)
    {
        IsEnabled = false;
        EncryptedSecret = encryptedSecret;
        LastUsedTimeStep = null;
        EnabledAt = null;
        UpdatedAt = now;
    }

    public void Enable(long lastUsedTimeStep, DateTime now)
    {
        IsEnabled = true;
        LastUsedTimeStep = lastUsedTimeStep;
        EnabledAt = now;
        UpdatedAt = now;
    }

    public void SetLastUsedStep(long step, DateTime now)
    {
        LastUsedTimeStep = step;
        UpdatedAt = now;
    }

    public void Disable(DateTime now)
    {
        IsEnabled = false;
        LastUsedTimeStep = null;
        EnabledAt = null;
        UpdatedAt = now;
    }
}
