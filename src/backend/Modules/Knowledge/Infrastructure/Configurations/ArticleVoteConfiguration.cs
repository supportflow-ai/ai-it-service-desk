using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Knowledge.Domain;

namespace ServiceDesk.Modules.Knowledge.Infrastructure.Configurations;

internal sealed class ArticleVoteConfiguration : IEntityTypeConfiguration<ArticleVote>
{
    public void Configure(EntityTypeBuilder<ArticleVote> entity)
    {
        entity.ToTable("article_votes");
        entity.HasKey(vote => new { vote.ArticleId, vote.UserId });
        entity.Property(vote => vote.ArticleId).HasColumnName("article_id");
        entity.Property(vote => vote.UserId).HasColumnName("user_id");
        entity.Property(vote => vote.IsHelpful).HasColumnName("is_helpful").IsRequired();
        entity.Property(vote => vote.CreatedAt).HasColumnName("created_at").IsRequired();
        entity.Property(vote => vote.UpdatedAt).HasColumnName("updated_at").IsRequired();
        entity.HasOne<Article>().WithMany().HasForeignKey(vote => vote.ArticleId).OnDelete(DeleteBehavior.Cascade);
    }
}
