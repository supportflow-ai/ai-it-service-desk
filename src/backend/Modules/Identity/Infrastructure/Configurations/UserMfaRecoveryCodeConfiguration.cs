using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class UserMfaRecoveryCodeConfiguration : IEntityTypeConfiguration<UserMfaRecoveryCode>
{
    public void Configure(EntityTypeBuilder<UserMfaRecoveryCode> entity)
    {
        entity.ToTable("user_mfa_recovery_codes");
        entity.HasKey(code => code.Id);
        entity.Property(code => code.Id).HasColumnName("id");
        entity.Property(code => code.UserId).HasColumnName("user_id").HasColumnType("text").IsRequired();
        entity.Property(code => code.CodeHash).HasColumnName("code_hash").HasMaxLength(128).IsRequired();
        entity.Property(code => code.UsedAt).HasColumnName("used_at");
        entity.Property(code => code.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.HasIndex(code => code.UserId);
        entity.HasOne<IdentityUser>().WithMany().HasForeignKey(code => code.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
