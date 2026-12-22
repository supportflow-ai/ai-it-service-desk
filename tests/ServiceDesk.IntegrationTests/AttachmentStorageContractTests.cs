using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Platform.Options;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.Platform.Storage;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Unit")]
public sealed class AttachmentStorageContractTests
{
    [Fact]
    public void MigrationSnapshotMatchesCurrentModel()
    {
        using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=offline_schema_only;Username=unused;Password=unused").Options);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void CanonicalGrantMigrationFollowsPublishedGrantAndOnlyExtendsItsTable()
    {
        using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=offline_schema_only;Username=unused;Password=unused").Options);
        var migrations = context.Database.GetMigrations().ToArray();
        var previous = Array.IndexOf(migrations, "20261103090000_AddAttachmentUploadGrant");
        var current = Array.IndexOf(migrations, "20261103090001_LinkAttachmentUploadGrant");
        Assert.True(previous >= 0 && current > previous);
        Assert.DoesNotContain(migrations, name => name.Contains("AddAttachmentUploadIntents", StringComparison.Ordinal));
        var sql = context.GetService<IMigrator>().GenerateScript(migrations[previous], migrations[current]);
        Assert.Contains("attachment_id", sql);
        Assert.Contains("HAVING COUNT(*) = 1", sql);
        Assert.DoesNotContain("DROP TABLE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE TABLE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(context.Model.GetEntityTypes(), entity => entity.ClrType.Name == "TicketAttachmentUpload");
    }

    [Fact]
    public async Task PresignedPut_UsesR2EndpointAndRequiredHeaders()
    {
        var options = new R2Options
        {
            Endpoint = "https://example.r2.cloudflarestorage.com",
            AccessKeyId = "synthetic-key",
            SecretAccessKey = "synthetic-secret-only-for-tests",
            Bucket = "configured-bucket"
        };
        using var adapter = new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance);
        var upload = await adapter.CreateUploadAsync(adapter.DefaultBucket, "tickets/test/pending/object", "image/png", 1024, DateTime.UtcNow.AddSeconds(900));
        Assert.Equal("https://example.r2.cloudflarestorage.com", new Uri(upload.Url).GetLeftPart(UriPartial.Authority));
        Assert.NotNull(upload.RequiredHeaders);
        Assert.True(upload.RequiredHeaders.ContainsKey("Content-Type"));
        Assert.Equal("image/png", upload.RequiredHeaders["Content-Type"]);
        Assert.True(upload.RequiredHeaders.ContainsKey("Content-Length"));
        Assert.Equal("1024", upload.RequiredHeaders["Content-Length"]);
        Assert.Contains("content-length", upload.Url, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1000, 1)]
    [InlineData(3000, 1)]
    [InlineData(0, 0)]
    public void RejectUnsafeSignature(int delay, int ttl)
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var url = $"https://example.test/?X-Amz-Date=20260101T000000Z&X-Amz-Expires={ttl}";
        Assert.Throws<ServiceDesk.SharedKernel.Application.ServiceUnavailableException>(() =>
            R2ObjectStorageService.ValidateUploadExpiry(url, start.AddMilliseconds(1999), start.AddMilliseconds(delay)));
    }

    [Fact]
    public async Task MinimumUploadExpiryIsPositiveAndDoesNotExtendTheGrant()
    {
        var options = new R2Options { Endpoint = "https://example.r2.cloudflarestorage.com", AccessKeyId = "synthetic-key", SecretAccessKey = "synthetic-secret-only-for-tests", Bucket = "private-test", UploadExpirySeconds = 2 };
        using var adapter = new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance);
        var clock = new Mock<TimeProvider>();
        var now = DateTimeOffset.UtcNow;
        clock.SetupSequence(t => t.GetUtcNow()).Returns(now).Returns(now.AddMinutes(2));
        using var delayed = new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance, clock.Object);
        var failure = await Assert.ThrowsAsync<ServiceDesk.SharedKernel.Application.ServiceUnavailableException>(() =>
            delayed.CreateUploadAsync(adapter.DefaultBucket, "delayed/file", "text/plain", 5, now.UtcDateTime.AddMinutes(1)));
        Assert.Equal("upload_expired", failure.Code);
        var successes = await Task.WhenAll(Enumerable.Range(0, 32).Select(async _ =>
        {
            var before = DateTime.UtcNow;
            var deadline = before.AddSeconds(2);
            ServiceDesk.SharedKernel.Application.Abstractions.PresignedUpload signed;
            try { signed = await adapter.CreateUploadAsync(adapter.DefaultBucket, "minimum/file", "text/plain", 5, deadline); }
            catch (ServiceDesk.SharedKernel.Application.ServiceUnavailableException ex) when (ex.Code == "upload_expired")
            {
                return false;
            }
            var after = DateTime.UtcNow;
            var query = QueryHelpers.ParseQuery(new Uri(signed.Url).Query);
            var seconds = int.Parse(query["X-Amz-Expires"].ToString(), CultureInfo.InvariantCulture);
            var at = DateTime.ParseExact(query["X-Amz-Date"].ToString(), "yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            Assert.InRange(seconds, 1, 2);
            Assert.True(at.AddSeconds(seconds) <= deadline);
            Assert.Equal(at.AddSeconds(seconds), signed.SignedUntilUtc);
            Assert.True(signed.SignedUntilUtc > after);
            return true;
        }));
        Assert.Contains(true, successes);
    }

    [Fact]
    public async Task PresignedGet_SetsAttachmentContentDisposition()
    {
        var options = new R2Options
        {
            Endpoint = "https://example.r2.cloudflarestorage.com",
            AccessKeyId = "synthetic-key",
            SecretAccessKey = "synthetic-secret-only-for-tests",
            Bucket = "configured-bucket"
        };
        using var adapter = new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance);
        var url = await adapter.GetPresignedDownloadUrlAsync(adapter.DefaultBucket, "tickets/test/file.html", 3600);
        Assert.Contains("response-content-disposition=attachment", url, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PresignedGetCanSetInlineContentDispositionForAvatars()
    {
        var options = new R2Options
        {
            Endpoint = "https://example.r2.cloudflarestorage.com",
            AccessKeyId = "synthetic-key",
            SecretAccessKey = "synthetic-secret-only-for-tests",
            Bucket = "configured-bucket"
        };
        using var adapter = new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance);

        var url = await adapter.GetPresignedDownloadUrlAsync(adapter.DefaultBucket, "avatars/user/avatar.png", 300,
            inline: true);

        Assert.Contains("response-content-disposition=inline", url, StringComparison.OrdinalIgnoreCase);
    }
}
