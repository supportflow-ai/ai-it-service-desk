using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ServiceDesk.Modules.Identity.Presentation;

internal sealed record BrowserAccessLifetime(TimeSpan Value);

// Mã gửi cho JavaScript chỉ dùng để đối chiếu CSRF với cookie HttpOnly.
// Mỗi lần đăng nhập có tên cookie riêng để phản hồi cũ không ghi đè tài khoản mới.
internal static class BrowserSession
{
    internal static bool Requested(HttpContext context) =>
        context.Request.Headers["X-Web-Session"] == "1";

    private static string Marker(string id, string value) =>
        $"web-{id}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))}";

    private static CookieOptions Options(TimeSpan lifetime) => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict,
        Path = "/", MaxAge = lifetime, IsEssential = true
    };

    internal static AuthSessionResponse Issue(HttpContext context, AuthSessionResponse response, string? session = null, bool force = false)
    {
        if (!force && !Requested(context)) return response;
        var id = session ?? Guid.NewGuid().ToString("N");
        var lifetime = context.RequestServices.GetRequiredService<BrowserAccessLifetime>().Value;
        context.Response.Headers.CacheControl = "no-store";
        if (session is null)
            RetirePreviousCookies(context, response.RefreshToken is not null);
        if (response.Token is { } accessToken)
            context.Response.Cookies.Append("__Host-sd-a-" + id, accessToken, Options(lifetime));
        if (response.RefreshToken is { } refresh)
            context.Response.Cookies.Append("__Host-sd-r-" + id, refresh, Options(Domain.RefreshToken.Lifetime));
        return response with
        {
            Token = response.Token is null ? null : Marker(id, response.Token),
            RefreshToken = response.RefreshToken is null ? null : Marker(id, response.RefreshToken)
        };
    }

    internal static string? Read(HttpContext context, string? marker, bool refresh, out string? id)
    {
        id = null;
        if (marker is null || !TryGetSessionId(marker, out var key)) return null;
        var value = context.Request.Cookies[(refresh ? "__Host-sd-r-" : "__Host-sd-a-") + key];
        if (string.IsNullOrEmpty(value) || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(marker), Encoding.UTF8.GetBytes(Marker(key, value)))) return null;
        id = key;
        return value;
    }

    internal static string? ReadAccessTokenForSession(HttpContext context, string sessionId) =>
        Guid.TryParseExact(sessionId, "N", out _) ? context.Request.Cookies["__Host-sd-a-" + sessionId] : null;

    private static bool TryGetSessionId(string? marker, out string key)
    {
        key = string.Empty;
        if (marker is not { Length: 101 } || !marker.StartsWith("web-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(marker.AsSpan(4, 32), "N", out var parsed) || !marker.AsSpan(37).ToString().All(Uri.IsHexDigit))
            return false;
        key = parsed.ToString("N");
        return true;
    }

    // Chỉ dọn tên cookie đã đi cùng request. Phản hồi muộn không biết id mới.
    private static void RetirePreviousCookies(HttpContext context, bool login)
    {
        const string access = "__Host-sd-a-";
        const string refresh = "__Host-sd-r-";
        foreach (var name in context.Request.Cookies.Keys)
        {
            if (!name.StartsWith(access, StringComparison.Ordinal)
                && !name.StartsWith(refresh, StringComparison.Ordinal)) continue;
            var id = name[access.Length..];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            if (!login && context.Request.Cookies.ContainsKey(refresh + id)) continue;
            context.Response.Cookies.Delete(name, Options(TimeSpan.Zero));
        }
    }

    internal static void Clear(HttpContext context, string id)
    {
        context.Response.Cookies.Delete("__Host-sd-a-" + id, Options(TimeSpan.Zero));
        context.Response.Cookies.Delete("__Host-sd-r-" + id, Options(TimeSpan.Zero));
    }
}
