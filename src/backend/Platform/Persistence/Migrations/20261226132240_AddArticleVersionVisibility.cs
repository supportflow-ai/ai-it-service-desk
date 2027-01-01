using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ServiceDesk.Platform.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddArticleVersionVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "visibility",
                schema: "public",
                table: "article_versions",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql("UPDATE public.article_versions av SET visibility = a.visibility FROM public.articles a WHERE a.\"Id\" = av.article_id;");

            migrationBuilder.AlterColumn<int>(
                name: "visibility",
                schema: "public",
                table: "article_versions",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "visibility",
                schema: "public",
                table: "article_versions");
        }
    }
}
