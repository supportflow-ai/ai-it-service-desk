using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class EmailVerificationCodeConfiguration : IEntityTypeConfiguration<EmailVerificationCode>
{
    public void Configure(EntityTypeBuilder<EmailVerificationCode> entity)
    {
        entity.ToTable("email_verification_codes");
        entity.HasKey(code => code.Id);
        entity.Property(code => code.Id).HasColumnName("id");
        entity.Property(code => code.UserId).HasColumnName("user_id").HasColumnType("text");
        entity.Property(code => code.TargetEmail).HasColumnName("target_email").HasColumnType("text").IsRequired();
        entity.Property(code => code.CodeHash).HasColumnName("code_hash").HasMaxLength(128);
        entity.Property(code => code.FailedAttempts).HasColumnName("failed_attempts").HasDefaultValue(0).IsRequired();
        entity.Property(code => code.ExpiresAt).HasColumnName("expires_at").IsRequired();
        entity.Property(code => code.UsedAt).HasColumnName("used_at");
        entity.Property(code => code.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.Property(code => code.ProtectedCode).HasColumnName("protected_code");
        entity.Property(code => code.DeliveryAttempts).HasColumnName("delivery_attempts").HasDefaultValue(0).IsRequired();
        entity.Property(code => code.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
        entity.Property(code => code.LeaseId).HasColumnName("lease_id");
        entity.Property(code => code.LeaseUntil).HasColumnName("lease_until");
        entity.Property(code => code.DeliveredAt).HasColumnName("delivered_at");
        entity.Property(code => code.DeliveryFailureCode).HasColumnName("delivery_failure_code").HasMaxLength(64);
        entity.HasIndex(code => new { code.UserId, code.ExpiresAt });
        entity.HasOne<IdentityUser>().WithMany().HasForeignKey(code => code.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
