namespace ServiceDesk.Modules.Ticketing.Application.Conversation;

public interface IPurgeConversationReceipts
{
    const int BatchSize = 250;
    Task<TimeSpan?> OldestExpiredAgeAsync(CancellationToken ct);
    Task<int> RunBatchAsync(CancellationToken ct);
}
