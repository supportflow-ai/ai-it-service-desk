using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace ServiceDesk.Platform.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeVisibilityAndFts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "visibility",
                schema: "public",
                table: "articles",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""
                CREATE EXTENSION IF NOT EXISTS unaccent;

                CREATE OR REPLACE FUNCTION public.immutable_unaccent(text)
                RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT AS
                $$ SELECT public.unaccent('public.unaccent', $1) $$;
                """);

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "search_vector",
                schema: "public",
                table: "articles",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "setweight(to_tsvector('simple', coalesce(public.immutable_unaccent(title), '')), 'A') || setweight(to_tsvector('simple', coalesce(public.immutable_unaccent(content), '')), 'B')",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_articles_search_vector",
                schema: "public",
                table: "articles",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "GIN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_articles_search_vector",
                schema: "public",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "search_vector",
                schema: "public",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "visibility",
                schema: "public",
                table: "articles");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS public.immutable_unaccent(text);");
        }
    }
}
