using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Ticketing.Application.Conversation;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class PostgresReceiptPurge(DbContext context, IClock clock) : IPurgeConversationReceipts
{
    // ctid chỉ dùng trong một câu lệnh, sau khi khóa bản ghi.
    internal const string Sql = """
        WITH batch AS (
            SELECT ctid FROM public.conversation_receipts
            WHERE "ExpiresAt" <= {0}
            ORDER BY "ExpiresAt", "TicketId", "ActorId", "IsInternal", "Key"
            LIMIT 250 FOR UPDATE SKIP LOCKED
        )
        DELETE FROM public.conversation_receipts AS r USING batch
        WHERE r.ctid = batch.ctid AND r."ExpiresAt" <= {0}
        """;

    public async Task<TimeSpan?> OldestExpiredAgeAsync(CancellationToken ct)
    {
        var now = clock.UtcNow.UtcDateTime;
        var oldest = await context.Set<ConversationReceipt>().Where(r => r.ExpiresAt <= now)
            .OrderBy(r => r.ExpiresAt).Select(r => (DateTime?)r.ExpiresAt).FirstOrDefaultAsync(ct);
        return now - oldest;
    }

    public Task<int> RunBatchAsync(CancellationToken ct) =>
        context.Database.ExecuteSqlRawAsync(Sql, new object[] { clock.UtcNow.UtcDateTime }, ct);
}
