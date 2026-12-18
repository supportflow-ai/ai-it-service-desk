namespace ServiceDesk.Modules.Ticketing.Infrastructure;

internal sealed class ConversationReceipt
{
    public Guid ActorId { get; init; }
    public Guid TicketId { get; init; }
    public bool IsInternal { get; init; }
    public Guid Key { get; init; }
    public required string Fingerprint { get; init; }
    public Guid CommentId { get; init; }
    public DateTime ExpiresAt { get; init; }
}
