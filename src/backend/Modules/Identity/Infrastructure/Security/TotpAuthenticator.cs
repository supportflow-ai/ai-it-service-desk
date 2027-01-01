using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal static class TotpAuthenticator
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    internal static string NewSecret() => EncodeBase32(RandomNumberGenerator.GetBytes(20));

    internal static long? FindMatchingStep(string secret, string code, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) return null;
        var current = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)).ToUnixTimeSeconds() / 30;
        for (var step = current - 1; step <= current + 1; step++)
        {
            var expected = Generate(secret, step);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(code))) return step;
        }
        return null;
    }

    internal static string Generate(string secret, long step)
    {
        var key = DecodeBase32(secret);
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> digest = stackalloc byte[20];
        HMACSHA1.HashData(key, counter, digest);
        var offset = digest[^1] & 0x0f;
        var binary = ((digest[offset] & 0x7f) << 24) | (digest[offset + 1] << 16) |
                     (digest[offset + 2] << 8) | digest[offset + 3];
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    internal static string EncodeBase32(ReadOnlySpan<byte> bytes)
    {
        var output = new StringBuilder((bytes.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return output.ToString();
    }

    private static byte[] DecodeBase32(string value)
    {
        var output = new byte[value.Length * 5 / 8];
        var buffer = 0;
        var bits = 0;
        var index = 0;
        foreach (var character in value.ToUpperInvariant())
        {
            var digit = Alphabet.IndexOf(character, StringComparison.Ordinal);
            if (digit < 0) throw new FormatException("Invalid Base32 secret.");
            buffer = (buffer << 5) | digit;
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            output[index++] = (byte)(buffer >> bits);
        }
        return output;
    }
}
