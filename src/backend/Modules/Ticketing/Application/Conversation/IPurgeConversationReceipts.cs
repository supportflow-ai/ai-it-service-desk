namespace ServiceDesk.Modules.Ticketing.Application.Conversation;

public interface IPurgeConversationReceipts
{
    Task<int> RunBatchAsync(CancellationToken ct);
}
