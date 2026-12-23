using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Infrastructure.Notifications;

internal sealed class EmailVerificationWakeup : IDisposable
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
    public Task<bool> WaitAsync(int seconds, CancellationToken cancellationToken) =>
        signal.WaitAsync(TimeSpan.FromSeconds(seconds), cancellationToken);
    public void Dispose() => signal.Dispose();
}

internal sealed class EmailVerificationQueueProcessor(EmailVerificationWakeup wakeup, IServiceScopeFactory scopes,
    IClock clock, ILogger<EmailVerificationQueueProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var gateway = scope.ServiceProvider.GetRequiredService<IEmailVerificationGateway>();
                wakeup.Drain();
                var claim = await gateway.ClaimAsync(clock.UtcNow.UtcDateTime, stoppingToken);
                if (claim is not null)
                {
                    seconds = 1;
                    try
                    {
                        if (claim.LeaseId is null)
                            continue;
                        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                        var user = await userManager.FindByEmailAsync(claim.TargetEmail);
                        if (user is null || user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email))
                        {
                            await gateway.CompleteDeliveryAsync(claim.Id, claim.LeaseId.Value, clock.UtcNow.UtcDateTime, stoppingToken);
                            continue;
                        }

                        var protector = scope.ServiceProvider.GetRequiredService<IOtpCodeProtector>();
                        string? newCode = null;
                        var codeHash = string.Empty;
                        var protectedCode = string.Empty;
                        if (claim.ProtectedCode is null)
                        {
                            newCode = RandomNumberGenerator.GetInt32(0, 1_000_000)
                                .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
                            codeHash = protector.Hash(claim.TargetEmail, "EmailVerification", newCode);
                            protectedCode = protector.Protect(claim.TargetEmail, claim.Id, newCode);
                        }
                        if (!await gateway.PrepareDeliveryAsync(claim.Id, claim.LeaseId.Value, codeHash, protectedCode,
                                clock.UtcNow.UtcDateTime, stoppingToken))
                        {
                            await gateway.CompleteDeliveryAsync(claim.Id, claim.LeaseId.Value, clock.UtcNow.UtcDateTime, stoppingToken);
                            continue;
                        }

                        if (!await gateway.RenewDeliveryAsync(claim.Id, claim.LeaseId.Value, clock.UtcNow.UtcDateTime, stoppingToken))
                            continue;

                        var code = newCode ?? protector.Unprotect(claim.TargetEmail, claim.Id, claim.ProtectedCode!);
                        var remaining = claim.ExpiresAt - clock.UtcNow.UtcDateTime;
                        if (remaining <= TimeSpan.Zero)
                        {
                            await gateway.CompleteDeliveryAsync(claim.Id, claim.LeaseId.Value, clock.UtcNow.UtcDateTime, stoppingToken);
                            continue;
                        }
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        timeout.CancelAfter(remaining < TimeSpan.FromSeconds(20) ? remaining : TimeSpan.FromSeconds(20));
                        await scope.ServiceProvider.GetRequiredService<IOtpSender>()
                            .SendEmailVerificationCodeAsync(user.Email, code, claim.ExpiresAt, timeout.Token);
                        await gateway.CompleteDeliveryAsync(claim.Id, claim.LeaseId.Value, clock.UtcNow.UtcDateTime, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                    catch (Exception exception)
                    {
                        var permanent = exception is FormatException or InvalidOperationException or CryptographicException ||
                                        exception is SmtpException smtp && (int)smtp.StatusCode >= 500;
                        if (claim.LeaseId is { } leaseId)
                            await gateway.FailDeliveryAsync(claim.Id, leaseId, clock.UtcNow.UtcDateTime, !permanent,
                                permanent ? "PermanentDeliveryFailure" : "TransientDeliveryFailure", stoppingToken);
                        logger.LogWarning("Xử lý gửi mã xác thực email thất bại ({ErrorType}, {CodeId}).",
                            exception.GetType().Name, claim.Id);
                    }

                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError("Hàng đợi xác thực email không khả dụng ({ErrorType}).", exception.GetType().Name);
            }

            try
            {
                seconds = await wakeup.WaitAsync(seconds, stoppingToken) ? 1 : Math.Min(8, seconds * 2);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
