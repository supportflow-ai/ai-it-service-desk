using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ServiceDesk.Platform.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeRagVectorIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector') THEN
                        CREATE EXTENSION vector;
                    END IF;
                END $$;
                """);

            migrationBuilder.CreateTable(
                name: "knowledge_index_jobs",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    article_id = table.Column<Guid>(type: "uuid", nullable: false),
                    article_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    profile_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    source_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    lease_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lease_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_index_jobs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_index_jobs_article_profile",
                schema: "public",
                table: "knowledge_index_jobs",
                columns: new[] { "article_id", "profile_id" });

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_index_jobs_poll",
                schema: "public",
                table: "knowledge_index_jobs",
                columns: new[] { "status", "next_attempt_at", "lease_until" });

            migrationBuilder.CreateIndex(
                name: "ux_knowledge_index_jobs_version_profile",
                schema: "public",
                table: "knowledge_index_jobs",
                columns: new[] { "article_version_id", "profile_id" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE TABLE public.knowledge_chunks (
                    id uuid NOT NULL PRIMARY KEY,
                    chunk_key character varying(64) NOT NULL,
                    article_id uuid NOT NULL REFERENCES public.articles ("Id") ON DELETE CASCADE,
                    article_version_id uuid NOT NULL REFERENCES public.article_versions ("Id") ON DELETE CASCADE,
                    version_number integer NOT NULL,
                    profile_id character varying(100) NOT NULL,
                    profile_hash character varying(64) NOT NULL,
                    chunk_index integer NOT NULL,
                    section character varying(300) NULL,
                    content text NOT NULL,
                    text_hash character varying(64) NOT NULL,
                    token_count integer NOT NULL,
                    embedding vector(384) NOT NULL,
                    is_active boolean NOT NULL DEFAULT TRUE,
                    published_at timestamp with time zone NOT NULL,
                    indexed_at timestamp with time zone NOT NULL
                );
                CREATE UNIQUE INDEX ux_knowledge_chunks_version_profile_idx
                    ON public.knowledge_chunks (article_version_id, profile_id, chunk_index);
                CREATE INDEX ix_knowledge_chunks_article_active
                    ON public.knowledge_chunks (article_id, profile_id, is_active);
                CREATE INDEX ix_knowledge_chunks_embedding_hnsw
                    ON public.knowledge_chunks USING hnsw (embedding vector_cosine_ops)
                    WHERE is_active = TRUE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS public.knowledge_chunks;");
            migrationBuilder.DropTable(
                name: "knowledge_index_jobs",
                schema: "public");
        }
    }
}
