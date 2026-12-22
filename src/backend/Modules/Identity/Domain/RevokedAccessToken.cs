namespace ServiceDesk.Modules.Identity.Domain;

public sealed class RevokedAccessToken
{
    private RevokedAccessToken()
    {
    }

    public string Jti { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime RevokedAt { get; private set; }

    public static RevokedAccessToken Create(string jti, DateTime expiresAtUtc, DateTime revokedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        if (jti.Length > 64) throw new ArgumentException("jti cannot exceed 64 characters.", nameof(jti));
        return new RevokedAccessToken
        {
            Jti = jti,
            ExpiresAt = AsUtc(expiresAtUtc),
            RevokedAt = AsUtc(revokedAtUtc)
        };
    }

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Utc
        ? value
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
