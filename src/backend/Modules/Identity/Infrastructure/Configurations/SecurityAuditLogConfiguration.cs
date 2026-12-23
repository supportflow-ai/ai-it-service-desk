using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class SecurityAuditLogConfiguration : IEntityTypeConfiguration<SecurityAuditLog>
{
    public void Configure(EntityTypeBuilder<SecurityAuditLog> entity)
    {
        entity.ToTable("security_audit_logs");
        entity.HasKey(log => log.Id);
        entity.Property(log => log.Id).HasColumnName("id");
        entity.Property(log => log.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        entity.Property(log => log.ActorUserId).HasColumnName("actor_user_id");
        entity.Property(log => log.TargetUserId).HasColumnName("target_user_id");
        entity.Property(log => log.Outcome).HasColumnName("outcome").HasMaxLength(16).IsRequired();
        entity.Property(log => log.IpAddress).HasColumnName("ip_address").HasMaxLength(64);
        entity.Property(log => log.UserAgent).HasColumnName("user_agent").HasMaxLength(256);
        entity.Property(log => log.DetailCode).HasColumnName("detail_code").HasMaxLength(64);
        entity.Property(log => log.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.HasIndex(log => log.CreatedAt).IsDescending();
        entity.HasIndex(log => new { log.TargetUserId, log.CreatedAt }).IsDescending(false, true);
        entity.HasIndex(log => new { log.EventType, log.CreatedAt }).IsDescending(false, true);
        entity.HasOne<IdentityUser>().WithMany().HasForeignKey(log => log.ActorUserId).OnDelete(DeleteBehavior.SetNull);
        entity.HasOne<IdentityUser>().WithMany().HasForeignKey(log => log.TargetUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
