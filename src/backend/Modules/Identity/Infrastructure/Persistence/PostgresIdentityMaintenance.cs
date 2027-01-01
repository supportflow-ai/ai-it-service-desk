using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Infrastructure.Persistence;

internal sealed class PostgresIdentityMaintenance(DbContext context) : IIdentityMaintenance
{
    public Task<int> PurgeExpiredMfaChallengesAsync(DateTime now, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.mfa_login_challenges
            WHERE id IN (SELECT id FROM public.mfa_login_challenges WHERE expires_at <= {now} ORDER BY expires_at LIMIT 500)
            """, cancellationToken);

    public Task<int> PurgeExpiredEmailVerificationCodesAsync(DateTime now, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.email_verification_codes
            WHERE id IN (SELECT id FROM public.email_verification_codes WHERE expires_at <= {now} ORDER BY expires_at LIMIT 500)
            """, cancellationToken);
}
