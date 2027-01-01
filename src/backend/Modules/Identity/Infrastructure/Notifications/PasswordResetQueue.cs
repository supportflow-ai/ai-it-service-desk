using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Passwords;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Notifications;

// Tín hiệu chỉ đánh thức replica cục bộ. PostgreSQL vẫn giữ job khi tiến trình dừng.
internal sealed class PasswordResetWakeup : IDisposable
{
    private readonly SemaphoreSlim signal = new(0, 1);

    public void Notify()
    {
        lock (signal)
        {
            if (signal.CurrentCount == 0) signal.Release();
        }
    }

    public void Drain() => signal.Wait(0);
    public Task<bool> WaitAsync(int seconds, CancellationToken ct) => signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
    public void Dispose() => signal.Dispose();
}

/// <summary>Worker chạy trong <c>Hosts/Worker</c>; phối hợp claim/lease trên PostgreSQL.</summary>
internal sealed class PasswordResetQueueProcessor(PasswordResetWakeup wakeup, IServiceScopeFactory scopes, IClock clock, ILogger<PasswordResetQueueProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IPasswordResetJobStore>();
                wakeup.Drain();
                var claim = await store.ClaimAsync(clock.UtcNow.UtcDateTime, stoppingToken);
                if (claim is not null)
                {
                    seconds = 1;
                    try
                    {
                        await scope.ServiceProvider.GetRequiredService<PasswordResetCodeIssuer>().ProcessAsync(claim, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        var permanent = ex is FormatException or InvalidOperationException or CryptographicException || ex is SmtpException smtp && (int)smtp.StatusCode >= 500;
                        await store.FailAsync(claim, clock.UtcNow.UtcDateTime, !permanent, permanent ? "PermanentDeliveryFailure" : "TransientDeliveryFailure", stoppingToken);
                        logger.LogWarning("Xử lý gửi OTP thất bại ({ErrorType}, {JobId}).", ex.GetType().Name, claim.Id);
                    }
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogError("Hàng đợi OTP không khả dụng ({ErrorType}).", ex.GetType().Name);
            }
            try
            {
                seconds = await wakeup.WaitAsync(seconds, stoppingToken) ? 1 : Math.Min(8, seconds * 2);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
