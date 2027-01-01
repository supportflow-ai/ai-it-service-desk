using System.Globalization;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceDesk.Platform.Options;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Platform.Storage;

/// <summary>
/// Cài đặt dịch vụ lưu trữ đối tượng Cloudflare R2 qua AWS SDK S3 (ADR-017).
/// </summary>
internal sealed class R2ObjectStorageService : IObjectStorageService, IDisposable
{
    private readonly TimeProvider _time;
    private readonly IAmazonS3? _s3Client;
    private readonly ILogger<R2ObjectStorageService> _logger;
    private readonly R2Options _options;

    public string DefaultBucket => _options.Bucket;
    public int UploadExpirySeconds => _options.UploadExpirySeconds;
    public int DownloadExpirySeconds => _options.DownloadExpirySeconds;

    public R2ObjectStorageService(IOptions<R2Options> options, ILogger<R2ObjectStorageService> logger, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _options = options.Value;

        if (_options.IsConfigured)
        {
            var config = new AmazonS3Config
            {
                ServiceURL = _options.Endpoint,
                AuthenticationRegion = "auto",
                ForcePathStyle = true
            };
            _s3Client = new AmazonS3Client(_options.AccessKeyId, _options.SecretAccessKey, config);
        }
    }

    private IAmazonS3 EnsureClient() =>
        _s3Client ?? throw new ServiceUnavailableException("Dịch vụ lưu trữ tệp (Cloudflare R2) chưa được cấu hình.");

    public async Task<PresignedUpload> CreateUploadAsync(
        string bucket,
        string key,
        string contentType,
        long size,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var client = EnsureClient();
        if (expiresAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Upload expiry must be a future UTC timestamp.", nameof(expiresAtUtc));

        if (expiresAtUtc <= _time.GetUtcNow().UtcDateTime)
            throw ServiceUnavailableException.UploadExpired();

        var sizeValue = size.ToString(CultureInfo.InvariantCulture);
        var request = new GetPreSignedUrlRequest
        {
            BucketName = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Expires = new DateTime(expiresAtUtc.Ticks - expiresAtUtc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc),
            Protocol = _options.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS,
            ContentType = contentType
        };
        request.Headers["Content-Length"] = sizeValue;

        var url = await client.GetPreSignedURLAsync(request).ConfigureAwait(false);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = contentType,
            ["Content-Length"] = sizeValue
        };

        var signedUntil = ValidateUploadExpiry(url, expiresAtUtc, _time.GetUtcNow().UtcDateTime);
        return new PresignedUpload(url, signedUntil, FormData: null, RequiredHeaders: headers);
    }

    internal static DateTime ValidateUploadExpiry(string url, DateTime deadline, DateTime now)
    {
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(url).Query);
        if (!query.TryGetValue("X-Amz-Date", out var date)
            || !DateTime.TryParseExact(date.ToString(), "yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start)
            || !query.TryGetValue("X-Amz-Expires", out var ttl)
            || !int.TryParse(ttl.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0 || (deadline - start).Ticks < seconds * TimeSpan.TicksPerSecond
            || start.AddSeconds(seconds) <= now)
            throw ServiceUnavailableException.UploadExpired();
        return start.AddSeconds(seconds);
    }

    public async Task<StoredObject?> StatAsync(
        string bucket,
        string key,
        CancellationToken cancellationToken = default)
    {
        var client = EnsureClient();
        var targetBucket = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket;

        try
        {
            var metadata = await client.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = targetBucket,
                Key = key
            }, cancellationToken).ConfigureAwait(false);

            return new StoredObject(metadata.ContentLength, metadata.Headers.ContentType, metadata.ETag);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

public async Task<StorageObjectPage> ListAsync(string bucket, string prefix, string? continuationToken, CancellationToken cancellationToken = default)
    {
        var result = await EnsureClient().ListObjectsV2Async(new ListObjectsV2Request
        {
            BucketName = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket,
            Prefix = prefix, ContinuationToken = continuationToken, MaxKeys = 100
        }, cancellationToken);
        return new StorageObjectPage((result.S3Objects ?? []).Select(value =>
            new StorageObjectEntry(value.Key, value.LastModified.ToUniversalTime())).ToArray(), result.NextContinuationToken);
    }

public async Task<byte[]> ReadAsync(string bucket, string key, string expectedETag, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (string.IsNullOrWhiteSpace(expectedETag)) throw new ArgumentException("ETag is required.", nameof(expectedETag));
        using var response = await EnsureClient().GetObjectAsync(new GetObjectRequest
        {
            BucketName = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket,
            Key = key,
            EtagToMatch = expectedETag
        }, cancellationToken);
        if (response.ContentLength <= 0 || response.ContentLength > maxBytes)
            throw new ArgumentException("Kích thước tệp thực tế không hợp lệ.");
        using var data = new MemoryStream();
        var buffer = new byte[32768];
        int read;
        while ((read = await response.ResponseStream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (data.Length + read > maxBytes) throw new ArgumentException("Kích thước tệp thực tế không hợp lệ.");
            await data.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return data.ToArray();
    }

    public async Task<byte[]> ReadPrefixAsync(string bucket, string key, string expectedETag, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (string.IsNullOrWhiteSpace(expectedETag)) throw new ArgumentException("ETag is required.", nameof(expectedETag));
        using var response = await EnsureClient().GetObjectAsync(new GetObjectRequest
        {
            BucketName = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket,
            Key = key,
            EtagToMatch = expectedETag,
            ByteRange = new ByteRange(0, maxBytes - 1)
        }, cancellationToken);
        if (response.ContentLength <= 0 || response.ContentLength > maxBytes)
            throw new ArgumentException("Kích thước phần đầu của tệp thực tế không hợp lệ.");
        using var data = new MemoryStream(maxBytes);
        var buffer = new byte[maxBytes];
        int read;
        while ((read = await response.ResponseStream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (data.Length + read > maxBytes) throw new ArgumentException("Kích thước phần đầu của tệp thực tế không hợp lệ.");
            await data.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return data.ToArray();
    }

    public async Task CopyAsync(
        string bucket,
        string source,
        string destination,
        string expectedETag,
        CancellationToken cancellationToken = default)
    {
        var client = EnsureClient();
        var targetBucket = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket;

        var request = new CopyObjectRequest
        {
            SourceBucket = targetBucket,
            SourceKey = source,
            DestinationBucket = targetBucket,
            DestinationKey = destination
        };

        if (!string.IsNullOrWhiteSpace(expectedETag))
        {
            request.ETagToMatch = expectedETag;
        }

        try
        {
            await client.CopyObjectAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.PreconditionFailed)
        {
            throw new ArgumentException("Bản sao tệp không khớp điều kiện ETag nguồn.", ex);
        }
    }

    public async Task DeleteAsync(
        string bucket,
        string key,
        CancellationToken cancellationToken = default)
    {
        var client = EnsureClient();
        var targetBucket = string.IsNullOrWhiteSpace(bucket) ? DefaultBucket : bucket;

        try
        {
            await client.DeleteObjectAsync(new DeleteObjectRequest
            {
                BucketName = targetBucket,
                Key = key
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi khi xóa object trong bucket {Bucket}", targetBucket);
            throw;
        }
    }

    public async Task<string> GetPresignedDownloadUrlAsync(
        string bucketName,
        string objectName,
        int expiryInSeconds = 300,
        CancellationToken cancellationToken = default,
        bool inline = false)
    {
        var client = EnsureClient();
        var effectiveExpiry = expiryInSeconds > 0 ? expiryInSeconds : _options.DownloadExpirySeconds;

        var request = new GetPreSignedUrlRequest
        {
            BucketName = string.IsNullOrWhiteSpace(bucketName) ? DefaultBucket : bucketName,
            Key = objectName,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddSeconds(effectiveExpiry),
            Protocol = _options.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS,
            ResponseHeaderOverrides = new ResponseHeaderOverrides
            {
                ContentDisposition = inline ? "inline" : "attachment"
            }
        };

        return await client.GetPreSignedURLAsync(request).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _s3Client?.Dispose();
    }
}
