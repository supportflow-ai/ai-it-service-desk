using Microsoft.Extensions.Logging;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.AIAssistance.Application.Rag;

public sealed record KnowledgeIndexSweepResult(
    int EnqueuedCount,
    int SucceededCount,
    int SupersededCount,
    int FailedCount);

public interface IProcessKnowledgeIndexJobs
{
    Task<KnowledgeIndexSweepResult> RunBatchAsync(int maxJobs = 10, CancellationToken cancellationToken = default);
}

internal sealed class ProcessKnowledgeIndexJobsUseCase(
    IKnowledgeIndexBridge knowledgeBridge,
    IKnowledgeIndexStore indexStore,
    IKnowledgeIndexClient indexClient,
    IClock clock,
    ILogger<ProcessKnowledgeIndexJobsUseCase>? logger = null) : IProcessKnowledgeIndexJobs
{
    public async Task<KnowledgeIndexSweepResult> RunBatchAsync(
        int maxJobs = 10,
        CancellationToken cancellationToken = default)
    {
        if (!indexClient.IsEnabled)
            return new KnowledgeIndexSweepResult(0, 0, 0, 0);

        var succeeded = 0;
        var superseded = 0;
        var failed = 0;

        var enqueued = await indexStore.EnqueueMissingPublishedAsync(
            indexClient.ProfileId, 50, cancellationToken, indexClient.ProfileHash);

        var safeMax = Math.Clamp(maxJobs, 1, 50);
        for (var i = 0; i < safeMax; i++)
        {
            var now = clock.UtcNow.UtcDateTime;
            var job = await indexStore.ClaimNextAsync(now, cancellationToken);
            if (job is null) break;

            var snapshot = await knowledgeBridge.GetPublishedVersionAsync(
                job.ArticleId, job.ArticleVersionId, cancellationToken);
            if (snapshot is null)
            {
                await indexStore.MarkSupersededAsync(job, clock.UtcNow.UtcDateTime, cancellationToken);
                superseded++;
                continue;
            }

            var currentHash = KnowledgeIndexJob.ComputeSnapshotHash(snapshot.Title, snapshot.Content);
            var preparedResult = await indexClient.PrepareAsync(snapshot, currentHash, cancellationToken);
            if (!preparedResult.Succeeded || preparedResult.Index is null)
            {
                await indexStore.FailAsync(
                    job,
                    clock.UtcNow.UtcDateTime,
                    preparedResult.Retryable,
                    preparedResult.FailureCode ?? "prepare_failed",
                    cancellationToken);
                failed++;
                continue;
            }

            if (indexClient.ProfileHash is not null && !string.Equals(preparedResult.Index.ProfileHash, indexClient.ProfileHash, StringComparison.OrdinalIgnoreCase))
            {
                logger?.LogWarning("Configured knowledge index profile hash differs from the prepared result; the job was marked failed.");
                await indexStore.FailAsync(job, clock.UtcNow.UtcDateTime, false, "profile_hash_mismatch", cancellationToken);
                failed++;
                continue;
            }

            var rechecked = await knowledgeBridge.GetPublishedVersionAsync(
                job.ArticleId, job.ArticleVersionId, cancellationToken);
            if (rechecked is null)
            {
                await indexStore.MarkSupersededAsync(job, clock.UtcNow.UtcDateTime, cancellationToken);
                superseded++;
                continue;
            }

            await indexStore.CompleteWithChunksAsync(
                job,
                preparedResult.Index,
                rechecked.PublishedAt,
                clock.UtcNow.UtcDateTime,
                cancellationToken);
            succeeded++;
        }

        return new KnowledgeIndexSweepResult(enqueued, succeeded, superseded, failed);
    }
}
