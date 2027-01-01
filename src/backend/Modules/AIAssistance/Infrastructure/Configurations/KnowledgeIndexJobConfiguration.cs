using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.AIAssistance.Domain;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure.Configurations;

internal sealed class KnowledgeIndexJobConfiguration : IEntityTypeConfiguration<KnowledgeIndexJob>
{
    public void Configure(EntityTypeBuilder<KnowledgeIndexJob> entity)
    {
        entity.ToTable("knowledge_index_jobs", "public");
        entity.HasKey(j => j.Id);
        entity.Property(j => j.Id).HasColumnName("id").ValueGeneratedNever();
        entity.Property(j => j.ArticleId).HasColumnName("article_id").IsRequired();
        entity.Property(j => j.ArticleVersionId).HasColumnName("article_version_id").IsRequired();
        entity.Property(j => j.VersionNumber).HasColumnName("version_number").IsRequired();
        entity.Property(j => j.ProfileId).HasColumnName("profile_id").HasMaxLength(100).IsRequired();
        entity.Property(j => j.ProfileHash).HasColumnName("profile_hash").HasMaxLength(64);
        entity.Property(j => j.SourceHash).HasColumnName("source_hash").HasMaxLength(64).IsRequired();
        entity.Property(j => j.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
        entity.Property(j => j.Attempts).HasColumnName("attempts").IsRequired();
        entity.Property(j => j.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
        entity.Property(j => j.LeaseId).HasColumnName("lease_id");
        entity.Property(j => j.LeaseUntil).HasColumnName("lease_until");
        entity.Property(j => j.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        entity.Property(j => j.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.Property(j => j.UpdatedAt).HasColumnName("updated_at").IsRequired();
        entity.Property(j => j.CompletedAt).HasColumnName("completed_at");

        entity.HasIndex(j => new { j.ArticleVersionId, j.ProfileId })
            .IsUnique()
            .HasDatabaseName("ux_knowledge_index_jobs_version_profile");
        entity.HasIndex(j => new { j.Status, j.NextAttemptAt, j.LeaseUntil })
            .HasDatabaseName("ix_knowledge_index_jobs_poll");
        entity.HasIndex(j => new { j.ArticleId, j.ProfileId })
            .HasDatabaseName("ix_knowledge_index_jobs_article_profile");
    }
}
