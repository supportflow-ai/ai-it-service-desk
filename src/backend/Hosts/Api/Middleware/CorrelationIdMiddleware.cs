using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ServiceDesk.Api.Middleware;

/// <summary>
/// Chuẩn hóa và gắn mã tương quan (<c>X-Correlation-Id</c>) vào phản hồi HTTP cùng ngữ cảnh log.
/// Chỉ chấp nhận giá trị ASCII an toàn (1–64 ký tự, không ký tự điều khiển/CR/LF) để chống log forging.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";
    private const int MaxLength = 64;

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].FirstOrDefault();
        var correlationId = IsValid(incoming) ? incoming! : context.TraceIdentifier;

        context.TraceIdentifier = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await next(context);
        }
    }

    internal static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
            return false;

        foreach (var ch in value)
        {
            var allowed = (ch is >= 'a' and <= 'z') ||
                          (ch is >= 'A' and <= 'Z') ||
                          (ch is >= '0' and <= '9') ||
                          ch is '-' or '_' or '.';
            if (!allowed)
                return false;
        }

        return true;
    }
}
