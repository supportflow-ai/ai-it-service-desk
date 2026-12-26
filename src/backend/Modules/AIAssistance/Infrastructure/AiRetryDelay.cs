namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

internal static class AiRetryDelay
{
    internal static Task WaitAsync(HttpResponseMessage response, DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var remaining = deadline - now;
        if (remaining <= TimeSpan.Zero) throw new OperationCanceledException(cancellationToken);

        var retryAfter = response.Headers.RetryAfter;
        var requested = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - now : TimeSpan.FromMilliseconds(Random.Shared.Next(75, 126)));
        return Task.Delay(GetDelay(requested, remaining), cancellationToken);
    }

    internal static TimeSpan GetDelay(TimeSpan requested, TimeSpan remaining)
    {
        return GetDelay(requested, remaining, Random.Shared.Next(10, 51));
    }

    internal static TimeSpan GetDelay(TimeSpan requested, TimeSpan remaining, int jitterMilliseconds)
    {
        requested = requested > TimeSpan.Zero ? requested : TimeSpan.Zero;
        if (requested >= remaining) throw new OperationCanceledException("Retry delay exceeds timeout budget.");
        var jitter = TimeSpan.FromMilliseconds(jitterMilliseconds);
        var delay = jitter >= remaining - requested ? remaining : requested + jitter;
        return delay;
    }
}
