using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal sealed class MfaSecretProtector
{
    private readonly byte[] key;

    public MfaSecretProtector(IOptions<OtpProtectionOptions> options)
    {
        var master = Convert.FromBase64String(options.Value.Key);
        key = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, null, "SupportFlow.MFA.secret.v1"u8.ToArray());
    }

    public string Protect(string userId, string secret)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        var payload = new byte[12 + 16 + plain.Length];
        RandomNumberGenerator.Fill(payload.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(payload.AsSpan(0, 12), plain, payload.AsSpan(28), payload.AsSpan(12, 16), Encoding.UTF8.GetBytes(userId));
        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string userId, string protectedSecret)
    {
        var payload = Convert.FromBase64String(protectedSecret);
        if (payload.Length != 60) throw new CryptographicException("Invalid MFA secret payload.");
        var plain = new byte[32];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(userId));
        return Encoding.UTF8.GetString(plain);
    }
}
