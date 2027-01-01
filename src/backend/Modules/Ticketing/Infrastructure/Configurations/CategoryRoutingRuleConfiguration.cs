using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure.Configurations;

internal sealed class CategoryRoutingRuleConfiguration : IEntityTypeConfiguration<CategoryRoutingRule>
{
    public void Configure(EntityTypeBuilder<CategoryRoutingRule> entity)
    {
        entity.ToTable("category_routing_rules");
        entity.HasKey(rule => rule.CategoryId);

        entity.Property(rule => rule.CategoryId).HasColumnName("category_id").HasMaxLength(20).IsRequired();
        entity.Property(rule => rule.SupportTeamId).HasColumnName("support_team_id").IsRequired();
        entity.Property(rule => rule.IsActive).HasColumnName("is_active").HasDefaultValue(true).IsRequired();
        entity.Property(rule => rule.UpdatedAt).HasColumnName("updated_at").IsRequired();

        entity.HasIndex(rule => rule.SupportTeamId).HasDatabaseName("ix_category_routing_rules_support_team_id");
        entity.HasOne<SupportTeam>().WithMany().HasForeignKey(rule => rule.SupportTeamId).OnDelete(DeleteBehavior.Restrict);
        entity.Property<uint>("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
    }
}
