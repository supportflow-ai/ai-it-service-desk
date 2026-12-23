using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class MfaLoginChallengeConfiguration : IEntityTypeConfiguration<MfaLoginChallenge>
{
    public void Configure(EntityTypeBuilder<MfaLoginChallenge> entity)
    {
        entity.ToTable("mfa_login_challenges");
        entity.HasKey(challenge => challenge.Id);
        entity.Property(challenge => challenge.Id).HasColumnName("id");
        entity.Property(challenge => challenge.UserId).HasColumnName("user_id").HasColumnType("text").IsRequired();
        entity.Property(challenge => challenge.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        entity.Property(challenge => challenge.FailedAttempts).HasColumnName("failed_attempts").HasDefaultValue(0).IsRequired();
        entity.Property(challenge => challenge.ExpiresAt).HasColumnName("expires_at").IsRequired();
        entity.Property(challenge => challenge.ConsumedAt).HasColumnName("consumed_at");
        entity.Property(challenge => challenge.IsBrowserSession).HasColumnName("is_browser_session").HasDefaultValue(false).IsRequired();
        entity.Property(challenge => challenge.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.HasIndex(challenge => challenge.TokenHash).IsUnique();
        entity.HasIndex(challenge => challenge.ExpiresAt);
        entity.HasOne<IdentityUser>().WithMany().HasForeignKey(challenge => challenge.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
