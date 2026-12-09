using Moq;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class R2TestHarnessTests
{
    [Fact]
    public void LoadFromEnvironment_ReadsDedicatedVariablesWithoutFallbackAndRedactsSecrets()
    {
        var values = new Dictionary<string, string?>
        {
            ["R2__Endpoint"] = "https://app-should-not-be-used.r2.cloudflarestorage.com",
            ["R2__AccessKeyId"] = "app-key",
            ["R2__SecretAccessKey"] = "app-secret-value",
            ["R2__Bucket"] = "app-bucket",
            [R2TestConfiguration.EndpointVariable] = "https://test.r2.cloudflarestorage.com",
            [R2TestConfiguration.AccessKeyIdVariable] = "test-key",
            [R2TestConfiguration.SecretAccessKeyVariable] = "sentinel-secret-value",
            [R2TestConfiguration.BucketVariable] = "r2-test-bucket"
        };

        var options = R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name));

        Assert.Equal("https://test.r2.cloudflarestorage.com", options.Endpoint);
        Assert.Equal("test-key", options.AccessKeyId);
        Assert.Equal("sentinel-secret-value", options.SecretAccessKey);
        Assert.Equal("r2-test-bucket", options.Bucket);
        Assert.Equal(900, options.UploadExpirySeconds);
        Assert.Equal(300, options.DownloadExpirySeconds);

        values[R2TestConfiguration.EndpointVariable] = "https://test.r2.cloudflarestorage.com/";
        Assert.Equal("https://test.r2.cloudflarestorage.com",
            R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name)).Endpoint);

        values[R2TestConfiguration.EndpointVariable] = "http://test.r2.cloudflarestorage.com";
        var httpEndpoint = Assert.Throws<InvalidOperationException>(() =>
            R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name)));
        Assert.Contains(R2TestConfiguration.EndpointVariable, httpEndpoint.Message);

        values[R2TestConfiguration.EndpointVariable] = "https://test.r2.cloudflarestorage.com";
        values[R2TestConfiguration.SecretAccessKeyVariable] = "SET_LOCALLY";
        Assert.Throws<InvalidOperationException>(() =>
            R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name)));
        values[R2TestConfiguration.SecretAccessKeyVariable] = "sentinel-secret-value";

        values.Remove(R2TestConfiguration.BucketVariable);
        var missing = Assert.Throws<InvalidOperationException>(() =>
            R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name)));
        Assert.Contains(R2TestConfiguration.BucketVariable, missing.Message);
        Assert.DoesNotContain("sentinel-secret-value", missing.Message);
        Assert.DoesNotContain("app-secret-value", missing.Message);

        values[R2TestConfiguration.BucketVariable] = "r2-test-bucket";
        values[R2TestConfiguration.EndpointVariable] = "https://user:pass@test.r2.cloudflarestorage.com/path";
        var invalidEndpoint = Assert.Throws<InvalidOperationException>(() =>
            R2TestConfiguration.LoadFromEnvironment(name => values.GetValueOrDefault(name)));
        Assert.Contains(R2TestConfiguration.EndpointVariable, invalidEndpoint.Message);
        Assert.DoesNotContain("user:pass", invalidEndpoint.Message);
    }

    [Fact]
    public async Task TrackedObjectStorage_RecordsKeysBeforeAwaitAndCleansOnlyOwnedKeys()
    {
        var inner = new Mock<IObjectStorageService>(MockBehavior.Strict);
        inner.SetupGet(s => s.DefaultBucket).Returns("r2-test-bucket");
        inner.SetupGet(s => s.UploadExpirySeconds).Returns(900);
        inner.SetupGet(s => s.DownloadExpirySeconds).Returns(300);

        inner.Setup(s => s.CreateUploadAsync("r2-test-bucket", "uploads/pending/t1/p1", "text/plain", 5, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("upload-url-error"));
        inner.Setup(s => s.CopyAsync("r2-test-bucket", "uploads/pending/t1/p1", "tickets/t1/attachments/f1", "etag-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("copy-response-lost"));
        inner.Setup(s => s.CopyAsync("r2-test-bucket", "tickets/t1/attachments/f1", "downloads/quarantine/q1", "etag-2", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var deleted = new List<string>();
        inner.Setup(s => s.DeleteAsync("r2-test-bucket", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, key, _) => deleted.Add(key))
            .Returns(Task.CompletedTask);

        var tracked = new TrackedObjectStorage(inner.Object);
        tracked.Track("r2-test-bucket", "tickets/t1/seed.txt");

        await Assert.ThrowsAsync<IOException>(() =>
            tracked.CreateUploadAsync("r2-test-bucket", "uploads/pending/t1/p1", "text/plain", 5, DateTime.UtcNow.AddMinutes(5)));
        await Assert.ThrowsAsync<IOException>(() =>
            tracked.CopyAsync("r2-test-bucket", "uploads/pending/t1/p1", "tickets/t1/attachments/f1", "etag-1"));
        await tracked.CopyAsync("r2-test-bucket", "tickets/t1/attachments/f1", "downloads/quarantine/q1", "etag-2");

        await tracked.CleanupAsync();

        Assert.Equal(
            new[]
            {
                "downloads/quarantine/q1",
                "tickets/t1/attachments/f1",
                "tickets/t1/seed.txt",
                "uploads/pending/t1/p1"
            },
            deleted.OrderBy(k => k, StringComparer.Ordinal));
        inner.Verify(s => s.ListAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RunWithCleanupAsync_PreservesOriginalFailureAndReportsCleanupFailures()
    {
        var inner = new Mock<IObjectStorageService>(MockBehavior.Strict);
        inner.SetupGet(s => s.DefaultBucket).Returns("r2-test-bucket");
        inner.Setup(s => s.DeleteAsync("r2-test-bucket", "uploads/pending/fail-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("delete-failed"));
        inner.Setup(s => s.DeleteAsync("r2-test-bucket", "tickets/t1/ok-2", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var tracked = new TrackedObjectStorage(inner.Object);
        tracked.Track("r2-test-bucket", "uploads/pending/fail-1");
        tracked.Track("r2-test-bucket", "tickets/t1/ok-2");

        var combined = await Assert.ThrowsAsync<AggregateException>(() =>
            TrackedObjectStorage.RunWithCleanupAsync(tracked, () => throw new InvalidOperationException("original-assertion")));

        Assert.Contains(combined.InnerExceptions, ex => ex is InvalidOperationException && ex.Message == "original-assertion");
        Assert.Contains(combined.InnerExceptions, ex => ex is AggregateException);
        Assert.DoesNotContain("r2-test-bucket", combined.ToString());
        inner.Verify(s => s.DeleteAsync("r2-test-bucket", "tickets/t1/ok-2", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RunWithCleanupAsync_ThrowsWhenBodyPassesButCleanupFails()
    {
        var inner = new Mock<IObjectStorageService>(MockBehavior.Strict);
        inner.SetupGet(s => s.DefaultBucket).Returns("r2-test-bucket");
        inner.Setup(s => s.DeleteAsync("r2-test-bucket", "tickets/t1/fail-cleanup", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("https://secret-url.invalid/?X-Amz-Signature=leak"));

        var tracked = new TrackedObjectStorage(inner.Object);
        tracked.Track("r2-test-bucket", "tickets/t1/fail-cleanup");

        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            TrackedObjectStorage.RunWithCleanupAsync(tracked, () => Task.CompletedTask));
        Assert.DoesNotContain("X-Amz-Signature", error.ToString());
        Assert.DoesNotContain("r2-test-bucket", error.ToString());
    }

    [Fact]
    public async Task TrackedObjectStorage_CleanupDoesNotDeleteKeysFromAnotherRun()
    {
        var inner = new Mock<IObjectStorageService>(MockBehavior.Strict);
        inner.SetupGet(s => s.DefaultBucket).Returns("r2-test-bucket");
        var deleted = new List<string>();
        inner.Setup(s => s.DeleteAsync("r2-test-bucket", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, key, _) => deleted.Add(key))
            .Returns(Task.CompletedTask);

        var runA = new TrackedObjectStorage(inner.Object);
        var runB = new TrackedObjectStorage(inner.Object);
        runA.Track("r2-test-bucket", "tickets/run-a/file.txt");
        runB.Track("r2-test-bucket", "tickets/run-b/file.txt");

        await runA.CleanupAsync();

        Assert.Equal(new[] { "tickets/run-a/file.txt" }, deleted);
    }
}
