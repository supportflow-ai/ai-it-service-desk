using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure.Configurations;

internal sealed class ConversationReceiptConfiguration : IEntityTypeConfiguration<ConversationReceipt>
{
    public void Configure(EntityTypeBuilder<ConversationReceipt> entity)
    {
        entity.ToTable("conversation_receipts");
        entity.HasKey(r => new { r.ActorId, r.TicketId, r.IsInternal, r.Key });
        entity.Property(r => r.Fingerprint).HasMaxLength(64);
        entity.HasIndex(r => r.ExpiresAt);
        entity.HasOne<TicketComment>().WithMany().HasForeignKey(r => r.CommentId).OnDelete(DeleteBehavior.Cascade);
    }
}
