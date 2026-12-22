using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Amazon.S3;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.IntegrationTests;

internal sealed class TrackedObjectStorage : IObjectStorageService
{
    private readonly IObjectStorageService _inner;
    private readonly ConcurrentDictionary<(string Bucket, string Key), byte> _tracked = new();

    public TrackedObjectStorage(IObjectStorageService inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    public string DefaultBucket => _inner.DefaultBucket;
    public int UploadExpirySeconds => _inner.UploadExpirySeconds;
    public int DownloadExpirySeconds => _inner.DownloadExpirySeconds;

    public void Track(string bucket, string key)
    {
        var resolvedBucket = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket;
        if (!string.IsNullOrWhiteSpace(resolvedBucket) && !string.IsNullOrWhiteSpace(key))
        {
            _tracked.TryAdd((resolvedBucket, key), 0);
        }
    }

    public Task<PresignedUpload> CreateUploadAsync(
        string bucket,
        string key,
        string contentType,
        long size,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        Track(bucket, key);
        return _inner.CreateUploadAsync(bucket, key, contentType, size, expiresAtUtc, cancellationToken);
    }

    public Task<StoredObject?> StatAsync(
        string bucket,
        string key,
        CancellationToken cancellationToken = default) =>
        _inner.StatAsync(bucket, key, cancellationToken);

    public Task<StorageObjectPage> ListAsync(
        string bucket,
        string prefix,
        string? continuationToken,
        CancellationToken cancellationToken = default) =>
        _inner.ListAsync(bucket, prefix, continuationToken, cancellationToken);

    public Task<byte[]> ReadAsync(
        string bucket,
        string key,
        string expectedETag,
        int maxBytes,
        CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(bucket, key, expectedETag, maxBytes, cancellationToken);

    public Task<byte[]> ReadPrefixAsync(
        string bucket,
        string key,
        string expectedETag,
        int maxBytes,
        CancellationToken cancellationToken = default) =>
        _inner.ReadPrefixAsync(bucket, key, expectedETag, maxBytes, cancellationToken);

    public Task CopyAsync(
        string bucket,
        string source,
        string destination,
        string expectedETag,
        CancellationToken cancellationToken = default)
    {
        Track(bucket, destination);
        return _inner.CopyAsync(bucket, source, destination, expectedETag, cancellationToken);
    }

    public Task DeleteAsync(
        string bucket,
        string key,
        CancellationToken cancellationToken = default) =>
        _inner.DeleteAsync(bucket, key, cancellationToken);

    public Task<string> GetPresignedDownloadUrlAsync(
        string bucketName,
        string objectName,
        int expiryInSeconds = 300,
        CancellationToken cancellationToken = default,
        bool inline = false) =>
        _inner.GetPresignedDownloadUrlAsync(bucketName, objectName, expiryInSeconds, cancellationToken, inline);

    public async Task CleanupAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        var errors = new List<Exception>();

        foreach (var (bucket, key) in _tracked.Keys)
        {
            try
            {
                await _inner.DeleteAsync(bucket, key, cts.Token).ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                errors.Add(new InvalidOperationException(
                    $"Failed to clean up test object '{key}' (S3 status {(int)ex.StatusCode})."));
            }
            catch (Exception ex)
            {
                errors.Add(new InvalidOperationException(
                    $"Failed to clean up test object '{key}' ({ex.GetType().Name})."));
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException($"Cleanup failed for {errors.Count} tracked test object(s).", errors);
        }
    }

    public static async Task RunWithCleanupAsync(
        TrackedObjectStorage tracked,
        Func<Task> body,
        TimeSpan? cleanupTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(body);

        Exception? bodyException = null;
        try
        {
            await body().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            bodyException = ex;
        }

        Exception? cleanupException = null;
        try
        {
            await tracked.CleanupAsync(cleanupTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            cleanupException = ex;
        }

        if (bodyException is not null && cleanupException is not null)
        {
            throw new AggregateException("Test failed and R2 object cleanup also failed.", bodyException, cleanupException);
        }

        if (bodyException is not null)
        {
            ExceptionDispatchInfo.Capture(bodyException).Throw();
        }

        if (cleanupException is not null)
        {
            ExceptionDispatchInfo.Capture(cleanupException).Throw();
        }
    }
}
