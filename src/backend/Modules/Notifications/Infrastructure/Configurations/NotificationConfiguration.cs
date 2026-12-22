using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Notifications.Domain;

namespace ServiceDesk.Modules.Notifications.Infrastructure.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> entity)
    {
        entity.ToTable("notifications", "public");
        entity.HasKey(n => n.Id);

        entity.Property(n => n.Id).HasColumnName("id");
        entity.Property(n => n.RecipientUserId).HasColumnName("recipient_user_id").IsRequired();
        entity.Property(n => n.EventType).HasColumnName("event_type").HasMaxLength(Notification.MaxEventTypeLength).IsRequired();
        entity.Property(n => n.Title).HasColumnName("title").HasMaxLength(Notification.MaxTitleLength).IsRequired();
        entity.Property(n => n.Body).HasColumnName("body").HasMaxLength(Notification.MaxBodyLength).IsRequired();
        entity.Property(n => n.EntityType).HasColumnName("entity_type").HasMaxLength(Notification.MaxEntityTypeLength);
        entity.Property(n => n.EntityId).HasColumnName("entity_id");
        entity.Property(n => n.IsRead).HasColumnName("is_read").HasDefaultValue(false).IsRequired();
        entity.Property(n => n.ReadAt).HasColumnName("read_at");
        entity.Property(n => n.DeduplicationKey).HasColumnName("deduplication_key").HasMaxLength(Notification.MaxDeduplicationKeyLength);
        entity.Property(n => n.CreatedAt).HasColumnName("created_at").IsRequired();

        entity.HasIndex(n => new { n.RecipientUserId, n.CreatedAt, n.Id })
            .HasDatabaseName("ix_notifications_recipient_created")
            .IsDescending(false, true, true);

        entity.HasIndex(n => n.RecipientUserId)
            .HasDatabaseName("ix_notifications_recipient_unread")
            .HasFilter("is_read = FALSE");

        entity.HasIndex(n => n.DeduplicationKey)
            .HasDatabaseName("ux_notifications_dedup")
            .IsUnique()
            .HasFilter("deduplication_key IS NOT NULL");
    }
}
