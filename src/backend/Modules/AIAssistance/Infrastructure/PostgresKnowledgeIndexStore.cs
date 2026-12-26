using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Infrastructure.Options;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

internal sealed class PostgresKnowledgeIndexStore(
    DbContext context,
    IOptions<KnowledgeIndexOptions> knowledgeOptions,
    IOptions<AiOptions> aiOptions,
    IClock clock) : IKnowledgeIndexStore, IKnowledgeVectorSearch, IKnowledgeIndexTrigger
{
    private string EffectiveProfileId => knowledgeOptions.Value.Resolve(aiOptions.Value).ProfileId;
    private string? EffectiveProfileHash => knowledgeOptions.Value.Resolve(aiOptions.Value).ProfileHash;

    public Task EnqueuePublishedVersionAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        CancellationToken cancellationToken = default)
    {
        var sourceHash = KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content);
        return EnqueueIfMissingAsync(snapshot, EffectiveProfileId, sourceHash, cancellationToken, EffectiveProfileHash);
    }

    public Task MarkArchivedAsync(Guid articleId, CancellationToken cancellationToken = default) =>
        DeactivateArticleAsync(articleId, clock.UtcNow.UtcDateTime, cancellationToken);

    public async Task<int> EnqueueMissingPublishedAsync(
        string profileId,
        int limit,
        CancellationToken cancellationToken = default,
        string? profileHash = null)
    {
        var safeLimit = Math.Clamp(limit, 1, 500);
        var missing = await context.Database.SqlQuery<MissingPublishedArticleRow>($"""
            SELECT a."Id" AS "ArticleId",
                   v."Id" AS "ArticleVersionId",
                   v.version_number AS "VersionNumber",
                   v.title AS "Title",
                   v.content AS "Content",
                   v.published_at AS "PublishedAt"
            FROM public.articles a
            INNER JOIN public.article_versions v
                ON v.article_id = a."Id" AND v.version_number = a.version
            WHERE a.status = 1
              AND NOT EXISTS (
                  SELECT 1 FROM public.knowledge_index_jobs j
                  WHERE j.article_version_id = v."Id"
                    AND j.profile_id = {profileId}
                    AND (CAST({profileHash} AS text) IS NULL OR j.profile_hash = {profileHash})
              )
            ORDER BY a.published_at ASC NULLS LAST, a."Id" ASC
            LIMIT {safeLimit}
            """).ToListAsync(cancellationToken);

        foreach (var row in missing)
        {
            var snapshot = new KnowledgeArticleIndexSnapshotDto(
                row.ArticleId, row.ArticleVersionId, row.VersionNumber, row.Title, row.Content, row.PublishedAt);
            var sourceHash = KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content);
            await EnqueueIfMissingAsync(snapshot, profileId, sourceHash, cancellationToken, profileHash);
        }

        return missing.Count;
    }

    public async Task EnqueueIfMissingAsync(
        KnowledgeArticleIndexSnapshotDto snapshot,
        string profileId,
        string sourceHash,
        CancellationToken cancellationToken = default,
        string? profileHash = null)
    {
        var now = clock.UtcNow.UtcDateTime;
        var jobId = Guid.NewGuid();
        var pending = KnowledgeIndexJob.StatusPending;
        var running = KnowledgeIndexJob.StatusRunning;
        var superseded = KnowledgeIndexJob.StatusSuperseded;

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {superseded}, lease_id = NULL, lease_until = NULL, updated_at = {now}, completed_at = {now}
            WHERE article_id = {snapshot.ArticleId}
              AND profile_id = {profileId}
              AND version_number < {snapshot.VersionNumber}
              AND status IN ({pending}, {running});
            """, cancellationToken);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.knowledge_index_jobs (
                id, article_id, article_version_id, version_number, profile_id,
                source_hash, profile_hash, status, attempts, next_attempt_at, created_at, updated_at
            ) VALUES (
                {jobId}, {snapshot.ArticleId}, {snapshot.ArticleVersionId}, {snapshot.VersionNumber}, {profileId},
                {sourceHash}, {profileHash}, {pending}, 0, {now}, {now}, {now}
            )
            ON CONFLICT (article_version_id, profile_id) DO UPDATE SET
                source_hash = EXCLUDED.source_hash,
                profile_hash = EXCLUDED.profile_hash,
                status = {pending},
                attempts = 0,
                failure_code = NULL,
                next_attempt_at = {now},
                lease_id = NULL,
                lease_until = NULL,
                completed_at = NULL,
                updated_at = {now}
            WHERE EXCLUDED.profile_hash IS NOT NULL
              AND knowledge_index_jobs.profile_hash IS DISTINCT FROM EXCLUDED.profile_hash;
            """, cancellationToken);
    }

    public async Task<KnowledgeIndexJob?> ClaimNextAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var leaseId = Guid.NewGuid();
        var leaseUntil = now.AddSeconds(KnowledgeIndexJob.LeaseSeconds);
        var pending = KnowledgeIndexJob.StatusPending;
        var running = KnowledgeIndexJob.StatusRunning;
        var failed = KnowledgeIndexJob.StatusFailed;

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {failed},
                lease_id = NULL,
                lease_until = NULL,
                failure_code = 'AttemptsExceeded',
                updated_at = {now},
                completed_at = {now}
            WHERE status = {running}
              AND lease_until IS NOT NULL
              AND lease_until <= {now}
              AND attempts >= {KnowledgeIndexJob.MaxAttempts};
            """, cancellationToken);

        var rows = await context.Set<KnowledgeIndexJob>().FromSqlInterpolated($"""
            UPDATE public.knowledge_index_jobs
            SET status = {running},
                lease_id = {leaseId},
                lease_until = {leaseUntil},
                attempts = attempts + 1,
                updated_at = {now}
            WHERE id = (
                SELECT id FROM public.knowledge_index_jobs
                WHERE (status = {pending} AND next_attempt_at <= {now})
                   OR (status = {running} AND lease_until IS NOT NULL AND lease_until <= {now} AND attempts < {KnowledgeIndexJob.MaxAttempts})
                ORDER BY next_attempt_at, created_at, id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING *;
            """).AsNoTracking().ToListAsync(cancellationToken);

        return rows.SingleOrDefault();
    }

    public async Task CompleteWithChunksAsync(
        KnowledgeIndexJob job,
        PreparedKnowledgeIndex prepared,
        DateTime publishedAt,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        var succeeded = KnowledgeIndexJob.StatusSucceeded;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var updated = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {succeeded},
                profile_hash = {prepared.ProfileHash},
                lease_id = NULL,
                lease_until = NULL,
                failure_code = NULL,
                updated_at = {now},
                completed_at = {now}
            WHERE id = {job.Id} AND lease_id = {job.LeaseId};
            """, cancellationToken);

        if (updated == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_chunks
            SET is_active = FALSE
            WHERE article_id = {prepared.ArticleId}
              AND profile_id = {prepared.ProfileId}
              AND is_active = TRUE;
            """, cancellationToken);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.knowledge_chunks
            WHERE article_version_id = {prepared.ArticleVersionId}
              AND profile_id = {prepared.ProfileId};
            """, cancellationToken);

        var publishedUtc = DateTime.SpecifyKind(publishedAt, DateTimeKind.Utc);
        foreach (var chunk in prepared.Chunks)
        {
            var vectorLiteral = FormatVectorLiteral(chunk.Embedding);
            var chunkRowId = Guid.NewGuid();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.knowledge_chunks (
                    id, chunk_key, article_id, article_version_id, version_number,
                    profile_id, profile_hash, chunk_index, section, content,
                    text_hash, token_count, embedding, is_active, published_at, indexed_at
                ) VALUES (
                    {chunkRowId}, {chunk.ChunkKey}, {prepared.ArticleId}, {prepared.ArticleVersionId}, {prepared.VersionNumber},
                    {prepared.ProfileId}, {prepared.ProfileHash}, {chunk.Index}, {chunk.Section}, {chunk.Content},
                    {chunk.TextHash}, {chunk.TokenCount}, CAST({vectorLiteral} AS vector), TRUE, {publishedUtc}, {now}
                );
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task MarkSupersededAsync(KnowledgeIndexJob job, DateTime now, CancellationToken cancellationToken = default)
    {
        var superseded = KnowledgeIndexJob.StatusSuperseded;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {superseded},
                lease_id = NULL,
                lease_until = NULL,
                updated_at = {now},
                completed_at = {now}
            WHERE id = {job.Id} AND lease_id = {job.LeaseId};
            """, cancellationToken);
    }

    public async Task FailAsync(
        KnowledgeIndexJob job,
        DateTime now,
        bool retryable,
        string failureCode,
        CancellationToken cancellationToken = default)
    {
        var safeCode = failureCode.Length <= 64 ? failureCode : failureCode[..64];
        var exhausted = !retryable || job.Attempts >= KnowledgeIndexJob.MaxAttempts;
        if (exhausted)
        {
            var failed = KnowledgeIndexJob.StatusFailed;
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.knowledge_index_jobs
                SET status = {failed},
                    lease_id = NULL,
                    lease_until = NULL,
                    failure_code = {safeCode},
                    updated_at = {now},
                    completed_at = {now}
                WHERE id = {job.Id} AND lease_id = {job.LeaseId};
                """, cancellationToken);
            return;
        }

        var backoffSeconds = Math.Min(60, 1 << Math.Min(job.Attempts, 6));
        var nextAttemptAt = now.AddSeconds(backoffSeconds);
        var pending = KnowledgeIndexJob.StatusPending;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {pending},
                lease_id = NULL,
                lease_until = NULL,
                failure_code = {safeCode},
                next_attempt_at = {nextAttemptAt},
                updated_at = {now}
            WHERE id = {job.Id} AND lease_id = {job.LeaseId};
            """, cancellationToken);
    }

    public async Task DeactivateArticleAsync(Guid articleId, DateTime now, CancellationToken cancellationToken = default)
    {
        var pending = KnowledgeIndexJob.StatusPending;
        var running = KnowledgeIndexJob.StatusRunning;
        var superseded = KnowledgeIndexJob.StatusSuperseded;

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_index_jobs
            SET status = {superseded},
                lease_id = NULL,
                lease_until = NULL,
                updated_at = {now},
                completed_at = {now}
            WHERE article_id = {articleId} AND status IN ({pending}, {running});
            """, cancellationToken);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.knowledge_chunks
            SET is_active = FALSE
            WHERE article_id = {articleId} AND is_active = TRUE;
            """, cancellationToken);
    }

    public async Task<IReadOnlyList<RetrievedKnowledgeChunk>> SearchPublishedAsync(
        float[] queryVector,
        string profileId,
        int topK,
        double minScore,
        CancellationToken cancellationToken = default,
        string? profileHash = null)
    {
        var safeTopK = Math.Clamp(topK, 1, 20);
        var vectorLiteral = FormatVectorLiteral(queryVector);

        // Enforce ACL at SQL boundary: only active chunks belonging to Published articles (Status = 1) may be retrieved.
        var rows = await context.Database.SqlQuery<RetrievedKnowledgeChunkRow>($"""
            SELECT c.article_id AS "ArticleId",
                   a.title AS "Title",
                   c.section AS "Section",
                   c.content AS "Snippet",
                   (1.0 - (c.embedding <=> CAST({vectorLiteral} AS vector))) AS "Score",
                   c.version_number AS "Version",
                   c.published_at AS "PublishedAt"
            FROM public.knowledge_chunks c
            INNER JOIN public.articles a ON a."Id" = c.article_id
            WHERE c.is_active = TRUE
              AND c.profile_id = {profileId}
              AND (CAST({profileHash} AS text) IS NULL OR c.profile_hash = {profileHash})
              AND a.status = 1
              AND c.version_number = a.version
              AND (1.0 - (c.embedding <=> CAST({vectorLiteral} AS vector))) >= {minScore}
            ORDER BY c.embedding <=> CAST({vectorLiteral} AS vector)
            LIMIT {safeTopK}
            """).ToListAsync(cancellationToken);

        return rows.Select(r => new RetrievedKnowledgeChunk(
            r.ArticleId, r.Title, r.Section, r.Snippet, r.Score, r.Version, r.PublishedAt)).ToArray();
    }

    internal static string FormatVectorLiteral(float[] vector)
    {
        if (vector.Length != KnowledgeIndexJob.VectorDimensions)
            throw new ArgumentException($"Expected vector of length {KnowledgeIndexJob.VectorDimensions}.", nameof(vector));

        var sb = new StringBuilder(vector.Length * 12 + 2);
        sb.Append('[');
        for (var i = 0; i < vector.Length; i++)
        {
            if (!float.IsFinite(vector[i]))
                throw new ArgumentException("Vector contains non-finite values.", nameof(vector));
            if (i > 0) sb.Append(',');
            sb.Append(vector[i].ToString("G9", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        return sb.ToString();
    }

    private sealed class MissingPublishedArticleRow
    {
        public Guid ArticleId { get; init; }
        public Guid ArticleVersionId { get; init; }
        public int VersionNumber { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Content { get; init; } = string.Empty;
        public DateTime PublishedAt { get; init; }
    }

    private sealed class RetrievedKnowledgeChunkRow
    {
        public Guid ArticleId { get; init; }
        public string Title { get; init; } = string.Empty;
        public string? Section { get; init; }
        public string Snippet { get; init; } = string.Empty;
        public double Score { get; init; }
        public int Version { get; init; }
        public DateTime PublishedAt { get; init; }
    }
}
