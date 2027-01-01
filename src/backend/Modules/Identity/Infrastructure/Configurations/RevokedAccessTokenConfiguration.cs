using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Infrastructure.Configurations;

internal sealed class RevokedAccessTokenConfiguration : IEntityTypeConfiguration<RevokedAccessToken>
{
    public void Configure(EntityTypeBuilder<RevokedAccessToken> entity)
    {
        entity.ToTable("revoked_access_tokens", "public");
        entity.HasKey(token => token.Jti);
        entity.Property(token => token.Jti).HasColumnName("jti").HasMaxLength(64).IsRequired();
        entity.Property(token => token.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        entity.Property(token => token.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamp with time zone").IsRequired();
        entity.HasIndex(token => token.ExpiresAt).HasDatabaseName("ix_revoked_access_tokens_expires_at");
    }
}
