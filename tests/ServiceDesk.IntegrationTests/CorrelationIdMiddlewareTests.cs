using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ServiceDesk.Api.Middleware;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class CorrelationIdMiddlewareTests
{
    [Fact]
    public async Task PreservesValidIncomingCorrelationId()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "trace-default" };
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = "req-2026_12.abc";
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, NullLogger<CorrelationIdMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal("req-2026_12.abc", context.TraceIdentifier);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\r\ninjected")]
    [InlineData("bad space")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65 chars
    public async Task RejectsInvalidOrUnsafeCorrelationIdAndFallsBackToTraceIdentifier(string? incoming)
    {
        var context = new DefaultHttpContext { TraceIdentifier = "trace-fallback-123" };
        if (incoming is not null)
        {
            context.Request.Headers[CorrelationIdMiddleware.HeaderName] = incoming;
        }
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, NullLogger<CorrelationIdMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal("trace-fallback-123", context.TraceIdentifier);
    }
}
