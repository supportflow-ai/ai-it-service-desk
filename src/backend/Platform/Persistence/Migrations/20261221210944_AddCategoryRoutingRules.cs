using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ServiceDesk.Platform.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoryRoutingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "category_routing_rules",
                schema: "public",
                columns: table => new
                {
                    category_id = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    support_team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_category_routing_rules", x => x.category_id);
                    table.ForeignKey(
                        name: "FK_category_routing_rules_support_teams_support_team_id",
                        column: x => x.support_team_id,
                        principalSchema: "public",
                        principalTable: "support_teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_category_routing_rules_support_team_id",
                schema: "public",
                table: "category_routing_rules",
                column: "support_team_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "category_routing_rules",
                schema: "public");
        }
    }
}
