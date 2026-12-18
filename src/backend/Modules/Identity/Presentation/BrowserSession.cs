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

    internal static AuthSessionResponse Issue(HttpContext context, AuthSessionResponse response, string? session = null)
    {
        if (!Requested(context)) return response;
        var id = session ?? Guid.NewGuid().ToString("N");
        var lifetime = context.RequestServices.GetRequiredService<BrowserAccessLifetime>().Value;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Cookies.Append("__Host-sd-a-" + id, response.Token, Options(lifetime));
        if (response.RefreshToken is { } refresh)
            context.Response.Cookies.Append("__Host-sd-r-" + id, refresh, Options(Domain.RefreshToken.Lifetime));
        return response with
        {
            Token = Marker(id, response.Token),
            RefreshToken = response.RefreshToken is null ? null : Marker(id, response.RefreshToken)
        };
    }

    internal static string? Read(HttpContext context, string? marker, bool refresh, out string? id)
    {
        id = null;
        if (marker is not { Length: 101 } || !marker.StartsWith("web-", StringComparison.Ordinal)
            || !Guid.TryParseExact(marker.AsSpan(4, 32), "N", out var parsed)) return null;
        var key = parsed.ToString("N");
        var value = context.Request.Cookies[(refresh ? "__Host-sd-r-" : "__Host-sd-a-") + key];
        if (string.IsNullOrEmpty(value) || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(marker), Encoding.UTF8.GetBytes(Marker(key, value)))) return null;
        id = key;
        return value;
    }

    internal static void Clear(HttpContext context, string id)
    {
        context.Response.Cookies.Delete("__Host-sd-a-" + id, Options(TimeSpan.Zero));
        context.Response.Cookies.Delete("__Host-sd-r-" + id, Options(TimeSpan.Zero));
    }
}
