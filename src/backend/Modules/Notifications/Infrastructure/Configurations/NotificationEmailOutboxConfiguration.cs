using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Notifications.Domain;

namespace ServiceDesk.Modules.Notifications.Infrastructure.Configurations;

internal sealed class NotificationEmailOutboxConfiguration : IEntityTypeConfiguration<NotificationEmailOutbox>
{
    public void Configure(EntityTypeBuilder<NotificationEmailOutbox> entity)
    {
        entity.ToTable("notification_email_outbox", "public");
        entity.HasKey(o => o.Id);

        entity.Property(o => o.Id).HasColumnName("id");
        entity.Property(o => o.NotificationId).HasColumnName("notification_id").IsRequired();
        entity.Property(o => o.RecipientUserId).HasColumnName("recipient_user_id").IsRequired();
        entity.Property(o => o.Subject).HasColumnName("subject").HasMaxLength(NotificationEmailOutbox.MaxSubjectLength).IsRequired();
        entity.Property(o => o.Body).HasColumnName("body").HasColumnType("text").IsRequired();
        entity.Property(o => o.Attempts).HasColumnName("attempts").HasDefaultValue(0).IsRequired();
        entity.Property(o => o.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
        entity.Property(o => o.LeaseId).HasColumnName("lease_id");
        entity.Property(o => o.LeaseUntil).HasColumnName("lease_until");
        entity.Property(o => o.SentAt).HasColumnName("sent_at");
        entity.Property(o => o.FailedPermanentlyAt).HasColumnName("failed_permanently_at");
        entity.Property(o => o.FailureCode).HasColumnName("failure_code").HasMaxLength(NotificationEmailOutbox.MaxFailureCodeLength);
        entity.Property(o => o.CreatedAt).HasColumnName("created_at").IsRequired();

        entity.HasOne<Notification>()
            .WithMany()
            .HasForeignKey(o => o.NotificationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(o => new { o.NextAttemptAt, o.CreatedAt })
            .HasDatabaseName("ix_notification_email_outbox_pending")
            .HasFilter("sent_at IS NULL AND failed_permanently_at IS NULL");
    }
}
