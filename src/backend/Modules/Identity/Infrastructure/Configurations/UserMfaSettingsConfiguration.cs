using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class UserMfaSettingsConfiguration : IEntityTypeConfiguration<UserMfaSettings>
{
    public void Configure(EntityTypeBuilder<UserMfaSettings> entity)
    {
        entity.ToTable("user_mfa_settings");
        entity.HasKey(settings => settings.UserId);
        entity.Property(settings => settings.UserId).HasColumnName("user_id").HasColumnType("text");
        entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(false).IsRequired();
        entity.Property(settings => settings.EncryptedSecret).HasColumnName("encrypted_secret").IsRequired();
        entity.Property(settings => settings.LastUsedTimeStep).HasColumnName("last_used_time_step");
        entity.Property(settings => settings.EnabledAt).HasColumnName("enabled_at");
        entity.Property(settings => settings.UpdatedAt).HasColumnName("updated_at").IsRequired();
        entity.HasOne<IdentityUser>().WithOne().HasForeignKey<UserMfaSettings>(settings => settings.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
