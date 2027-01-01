using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Notifications;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Modules.Identity.Infrastructure.Accounts;

namespace ServiceDesk.Modules.Identity.Infrastructure.Persistence;

internal sealed class PostgresEmailVerificationGateway(UserManager<IdentityUser> users, DbContext context,
    EmailVerificationWakeup wakeup, ILogger<PostgresEmailVerificationGateway> logger) : IEmailVerificationGateway
{
    public async Task<bool> IssueAsync(string normalizedEmail, Guid codeId, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"email-verification-codes:admission"}, 0))", cancellationToken);
        var pendingCount = await context.Set<EmailVerificationCode>().CountAsync(code =>
            code.UsedAt == null && code.ExpiresAt > now, cancellationToken);
        if (pendingCount >= EmailVerificationCode.PendingCapacity)
        {
            logger.LogWarning("Email verification pending capacity reached; request was not queued.");
            return false;
        }
        context.Set<EmailVerificationCode>().Add(EmailVerificationCode.Request(normalizedEmail, codeId, now));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        wakeup.Notify();
        return true;
    }

    public async Task<bool> PrepareDeliveryAsync(Guid id, Guid leaseId, string codeHash, string protectedCode, DateTime now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var candidate = await context.Set<EmailVerificationCode>().AsNoTracking()
            .SingleOrDefaultAsync(code => code.Id == id && code.LeaseId == leaseId && code.UsedAt == null &&
                code.ExpiresAt > now, cancellationToken);
        if (candidate is null) return false;
        var user = await users.FindByEmailAsync(candidate.TargetEmail);
        if (user is null) return false;
        await UserSessionLock.LockAsync(context, user.Id, cancellationToken);
        await context.Entry(user).ReloadAsync(cancellationToken);
        if (user.EmailConfirmed || !string.Equals(user.Email?.Trim(), candidate.TargetEmail, StringComparison.OrdinalIgnoreCase))
            return false;

        var code = (await context.Set<EmailVerificationCode>().FromSqlInterpolated($"""
            SELECT * FROM public.email_verification_codes
            WHERE id = {id} AND lease_id = {leaseId} AND used_at IS NULL AND expires_at > {now}
            FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (code is null || code.TargetEmail != candidate.TargetEmail) return false;
        if (code.UserId is not null && code.UserId != user.Id) return false;
        if (code.UserId is null)
        {
            if (string.IsNullOrWhiteSpace(codeHash) || string.IsNullOrWhiteSpace(protectedCode)) return false;
            await context.Set<EmailVerificationCode>().Where(value => value.UserId == user.Id && value.Id != id && value.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.UsedAt, now)
                    .SetProperty(value => value.ProtectedCode, (string?)null).SetProperty(value => value.LeaseId, (Guid?)null)
                    .SetProperty(value => value.LeaseUntil, (DateTime?)null), cancellationToken);
            code.PrepareForDelivery(user.Id, codeHash, protectedCode);
            await context.SaveChangesAsync(cancellationToken);
        }
        else if (code.CodeHash is null || code.ProtectedCode is null)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> VerifyAsync(string normalizedEmail, string codeHash, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var user = await users.FindByEmailAsync(normalizedEmail);
        if (user is null || user.EmailConfirmed) return false;
        await UserSessionLock.LockAsync(context, user.Id, cancellationToken);
        await context.Entry(user).ReloadAsync(cancellationToken);
        if (user.EmailConfirmed) return false;
        var code = (await context.Set<EmailVerificationCode>().FromSqlInterpolated($"""
            SELECT * FROM public.email_verification_codes
            WHERE user_id = {user.Id} AND used_at IS NULL AND expires_at > {now} AND failed_attempts < 5
            ORDER BY created_at DESC LIMIT 1 FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (code is null || code.CodeHash is null) return false;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code.CodeHash), Encoding.ASCII.GetBytes(codeHash)))
        {
            code.MarkFailed();
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        user.EmailConfirmed = true;
        IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        code.MarkUsed(now);
        context.Set<SecurityAuditLog>().Add(SecurityAuditLog.Create("EmailVerified", user.Id, user.Id, "Success", null, null, null, now));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<EmailVerificationCode?> ClaimAsync(DateTime now, CancellationToken cancellationToken)
    {
        var leaseId = Guid.NewGuid();
        var leaseUntil = now.AddMinutes(1);
        return (await context.Set<EmailVerificationCode>().FromSqlInterpolated($"""
            UPDATE public.email_verification_codes SET lease_id = {leaseId}, lease_until = {leaseUntil},
                delivery_attempts = delivery_attempts + 1
            WHERE id = (SELECT id FROM public.email_verification_codes
                WHERE used_at IS NULL AND expires_at > {now} AND delivered_at IS NULL
                  AND (user_id IS NULL OR protected_code IS NOT NULL)
                  AND delivery_attempts < 5 AND next_attempt_at <= {now} AND (lease_until IS NULL OR lease_until <= {now})
                ORDER BY created_at, id FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING *
            """).AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault();
    }

    public async Task<bool> RenewDeliveryAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken) =>
        await context.Set<EmailVerificationCode>().Where(code => code.Id == id && code.LeaseId == leaseId && code.UserId != null &&
                code.UsedAt == null && code.ExpiresAt > now && code.ProtectedCode != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(code => code.LeaseUntil, now.AddMinutes(1)), cancellationToken) == 1;

    public async Task CompleteDeliveryAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken)
    {
        await context.Set<EmailVerificationCode>().Where(code => code.Id == id && code.LeaseId == leaseId && code.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(code => code.DeliveredAt, now)
                .SetProperty(code => code.ProtectedCode, (string?)null).SetProperty(code => code.LeaseId, (Guid?)null)
                .SetProperty(code => code.LeaseUntil, (DateTime?)null).SetProperty(code => code.DeliveryFailureCode, (string?)null), cancellationToken);
    }

    public async Task FailDeliveryAsync(Guid id, Guid leaseId, DateTime now, bool retry, string failureCode,
        CancellationToken cancellationToken)
    {
        var claim = await context.Set<EmailVerificationCode>().AsNoTracking()
            .Where(code => code.Id == id && code.LeaseId == leaseId && code.UsedAt == null && code.ExpiresAt > now)
            .Select(code => new { code.DeliveryAttempts, code.ExpiresAt }).SingleOrDefaultAsync(cancellationToken);
        if (claim is null) return;
        var canRetry = retry && claim.DeliveryAttempts < 5 && now < claim.ExpiresAt;
        var next = now.AddSeconds(Math.Min(60, 5 * (1 << Math.Min(claim.DeliveryAttempts - 1, 4))));
        var query = context.Set<EmailVerificationCode>().Where(code => code.Id == id && code.LeaseId == leaseId && code.UsedAt == null);
        if (canRetry)
        {
            await query.ExecuteUpdateAsync(setters => setters.SetProperty(code => code.DeliveryFailureCode, failureCode)
                .SetProperty(code => code.NextAttemptAt, next).SetProperty(code => code.LeaseId, (Guid?)null)
                .SetProperty(code => code.LeaseUntil, (DateTime?)null), cancellationToken);
        }
        else
        {
            await query.ExecuteUpdateAsync(setters => setters.SetProperty(code => code.DeliveryFailureCode, failureCode)
                .SetProperty(code => code.ProtectedCode, (string?)null).SetProperty(code => code.LeaseId, (Guid?)null)
                .SetProperty(code => code.LeaseUntil, (DateTime?)null), cancellationToken);
        }
    }
}
