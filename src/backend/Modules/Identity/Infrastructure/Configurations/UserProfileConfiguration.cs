using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> entity)
    {
        entity.ToTable("user_profiles");
        entity.HasKey(profile => profile.UserId);
        entity.Property(profile => profile.UserId).HasColumnName("user_id").HasColumnType("text");
        entity.Property(profile => profile.DepartmentId).HasColumnName("department_id");
        entity.Property(profile => profile.AvatarUrl).HasColumnName("avatar_url").HasColumnType("character varying(500)").HasMaxLength(500);
        entity.Property(profile => profile.AvatarStorageKey).HasColumnName("avatar_storage_key").HasColumnType("character varying(300)").HasMaxLength(300);
        entity.Property(profile => profile.MustChangePassword).HasColumnName("must_change_password").HasDefaultValue(false).IsRequired();
        entity.Property(profile => profile.UpdatedAt).HasColumnName("updated_at").IsRequired();
        entity.HasIndex(profile => profile.DepartmentId).HasDatabaseName("ix_user_profiles_department_id");
        entity.HasOne<IdentityUser>().WithOne().HasForeignKey<UserProfile>(profile => profile.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(profile => profile.Department).WithMany().HasForeignKey(profile => profile.DepartmentId).OnDelete(DeleteBehavior.SetNull);
    }
}
