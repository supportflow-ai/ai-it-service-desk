using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ServiceDesk.Modules.Ticketing.Application.ConfirmAttachmentUpload;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Application.ReconcileAttachments;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Modules.Ticketing.Infrastructure;
using ServiceDesk.Platform.Clock;
using ServiceDesk.Platform.Options;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.Platform.Storage;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Collection("Attachment scanning resource")]
[Trait("Category", "R2Live")]
public sealed class AttachmentContentIntegrationTests(R2AttachmentContentFixture content, TicketIdempotencyPostgresFixture database)
    : IClassFixture<R2AttachmentContentFixture>, IClassFixture<TicketIdempotencyPostgresFixture>
{
    [Theory]
    [InlineData("clean")]
    [InlineData("infected")]
    [InlineData("disguised")]
    [InlineData("closed-ticket")]
    [InlineData("delete-storage-failure")]
    public async Task RealStorageAndScannerControlConfirmationAndPrivateDownload(string kind)
    {
        using var real = Storage();
        var tracked = new TrackedObjectStorage(real);
        await TrackedObjectStorage.RunWithCleanupAsync(tracked, async () =>
        {
            var actor = Guid.NewGuid();
            var token = await database.CreateTokenAsync(actor);
            var ticket = Ticket.Create(actor, "Content scan", "Disposable scanner and R2 test bucket", TicketCategories.NET, DateTime.UtcNow);
            await using (var db = database.CreateContext()) { db.Tickets.Add(ticket); await db.SaveChangesAsync(); }
            var bytes = kind == "infected" ? Eicar() : Encoding.UTF8.GetBytes("clean");
            var type = kind == "disguised" ? "image/png" : "text/plain";
            var name = kind == "disguised" ? "fake.png" : "evidence.txt";
            await using var host = database.First!.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.PostConfigure<R2Options>(Configure);
                services.PostConfigure<AttachmentScanningOptions>(options => { options.Host = content.ScannerHost; options.Port = content.ScannerPort; });
                services.RemoveAll<IObjectStorageService>();
                services.AddSingleton<IObjectStorageService>(tracked);
            }));
            using var api = host.CreateClient(); api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var issued = await api.PostAsJsonAsync($"/api/tickets/{ticket.Id}/attachments/upload-url", new { fileName = name, fileSizeBytes = bytes.Length, contentType = type });
            Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
            var grant = (await issued.Content.ReadFromJsonAsync<UploadUrlResult>())!;
            using var http = new HttpClient();
            using var payload = new ByteArrayContent(bytes); payload.Headers.ContentType = new MediaTypeHeaderValue(type);
            using var uploaded = await http.PutAsync(grant.UploadUrl, payload); Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            using var anonymous = await http.GetAsync($"{content.Endpoint}/{content.Bucket}/{grant.StorageKey}");
            Assert.Contains(anonymous.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
            Assert.NotEqual(bytes, await anonymous.Content.ReadAsByteArrayAsync());
            using var confirmed = await api.PostAsJsonAsync($"/api/tickets/{ticket.Id}/attachments/confirm", new { fileName = name, fileSizeBytes = bytes.Length, contentType = type, storageKey = grant.StorageKey });
            await using var verify = database.CreateContext();
            if (kind is "infected" or "disguised")
            {
                Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
                Assert.False(await verify.TicketAttachments.AnyAsync(a => a.TicketId == ticket.Id));
                Assert.Null((await verify.AttachmentUploadGrants.SingleAsync(g => g.StorageKey == grant.StorageKey)).AttachmentId);
                return;
            }
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
            var attachment = (await confirmed.Content.ReadFromJsonAsync<TicketAttachmentDto>())!;
            Assert.NotEqual(grant.StorageKey, attachment.StorageKey);
            using var replay = await api.PostAsJsonAsync($"/api/tickets/{ticket.Id}/attachments/confirm", new { fileName = name, fileSizeBytes = bytes.Length, contentType = type, storageKey = grant.StorageKey });
            Assert.Equal(attachment.Id, (await replay.Content.ReadFromJsonAsync<TicketAttachmentDto>())!.Id);
            using var response = await api.GetAsync($"/api/tickets/{ticket.Id}/attachments/download-url?storageKey={Uri.EscapeDataString(attachment.StorageKey)}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var url = (await response.Content.ReadFromJsonAsync<DownloadUrlResult>())!.DownloadUrl;
            using var downloaded = await http.GetAsync(url);
            Assert.Equal(bytes, await downloaded.Content.ReadAsByteArrayAsync());
            Assert.Equal("attachment", downloaded.Content.Headers.ContentDisposition?.DispositionType);
            using var unconfirmed = await api.GetAsync($"/api/tickets/{ticket.Id}/attachments/download-url?storageKey={Uri.EscapeDataString(grant.StorageKey)}");
            Assert.False(unconfirmed.IsSuccessStatusCode);

            var deletePath = $"/api/tickets/{ticket.Id}/attachments/{attachment.Id}";
            var strangerToken = await database.CreateTokenAsync(Guid.NewGuid());
            using var stranger = host.CreateClient();
            stranger.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", strangerToken);
            using var forbidden = await stranger.DeleteAsync(deletePath);
            Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

            if (kind == "closed-ticket")
            {
                await using var closing = database.CreateContext();
                var trackedTicket = await closing.Tickets.SingleAsync(t => t.Id == ticket.Id);
                trackedTicket.Cancel(DateTime.UtcNow);
                await closing.SaveChangesAsync();

                using var rejected = await api.DeleteAsync(deletePath);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.True(await verify.TicketAttachments.AnyAsync(a => a.Id == attachment.Id));
                Assert.NotNull(await tracked.StatAsync(tracked.DefaultBucket, attachment.StorageKey));
                return;
            }

            var adminToken = await database.CreateTokenAsync(Guid.NewGuid(), "Admin");
            if (kind == "delete-storage-failure")
            {
                // Observe a separate context after commit, then fail the object delete.
                // This reproduces the gap where a process interruption could leave the blob behind.
                var metadataCommittedBeforeDelete = false;
                var failingStorage = new Mock<IObjectStorageService>(MockBehavior.Strict);
                failingStorage.SetupGet(s => s.DefaultBucket).Returns(tracked.DefaultBucket);
                failingStorage.Setup(s => s.DeleteAsync(tracked.DefaultBucket, attachment.StorageKey, It.IsAny<CancellationToken>()))
                    .Returns(async () =>
                    {
                        await using var committed = database.CreateContext();
                        metadataCommittedBeforeDelete = !await committed.TicketAttachments.AnyAsync(a => a.Id == attachment.Id);
                        throw new IOException("injected delete failure");
                    });
                await using var failingHost = host.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IObjectStorageService>();
                    services.AddSingleton(failingStorage.Object);
                }));
                using var admin = failingHost.CreateClient();
                admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
                using var deleted = await admin.DeleteAsync(deletePath);
                Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
                Assert.True(metadataCommittedBeforeDelete);
                failingStorage.Verify(s => s.DeleteAsync(tracked.DefaultBucket, attachment.StorageKey, It.IsAny<CancellationToken>()), Times.Once);
                Assert.NotNull(await tracked.StatAsync(tracked.DefaultBucket, attachment.StorageKey));
            }
            else
            {
                using var admin = host.CreateClient();
                admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
                var results = await Task.WhenAll(api.DeleteAsync(deletePath), admin.DeleteAsync(deletePath));
                using var first = results[0];
                using var second = results[1];
                Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound },
                    results.Select(result => result.StatusCode).OrderBy(status => status));
                Assert.Null(await tracked.StatAsync(tracked.DefaultBucket, attachment.StorageKey));
            }
            verify.ChangeTracker.Clear();
            Assert.False(await verify.TicketAttachments.AnyAsync(a => a.Id == attachment.Id));
            var consumed = await verify.AttachmentUploadGrants.SingleAsync(g => g.StorageKey == grant.StorageKey);
            Assert.Null(consumed.AttachmentId);
            Assert.NotNull(consumed.ConsumedAt);
            using var retryAfterDelete = await api.PostAsJsonAsync($"/api/tickets/{ticket.Id}/attachments/confirm",
                new { fileName = name, fileSizeBytes = bytes.Length, contentType = type, storageKey = grant.StorageKey });
            Assert.Equal(HttpStatusCode.BadRequest, retryAfterDelete.StatusCode);
            using var afterDelete = await api.GetAsync($"/api/tickets/{ticket.Id}/attachments/download-url?storageKey={Uri.EscapeDataString(attachment.StorageKey)}");
            Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
            // An already-issued URL to the immutable download copy keeps its original lifetime.
            Assert.Equal(bytes, await http.GetByteArrayAsync(url));
        });
    }

    [Fact]
    public async Task APreviouslyWritableLegacyObjectCannotChangeTheScannedDownloadCopy()
    {
        using var real = Storage();
        var tracked = new TrackedObjectStorage(real);
        await TrackedObjectStorage.RunWithCleanupAsync(tracked, async () =>
        {
            var key = $"tickets/{Guid.NewGuid()}/legacy.txt";
            await PutAsync(tracked, key, "clean"u8.ToArray());
            using var scanner = new ClamAvAttachmentScanner(tracked, Options.Create(new AttachmentScanningOptions { Host = content.ScannerHost, Port = content.ScannerPort }));
            var metadata = new TicketAttachmentDto(Guid.NewGuid(), Guid.NewGuid(), "legacy.txt", 5, "text/plain", key, Guid.NewGuid(), DateTime.UtcNow);
            var safeKey = await scanner.PrepareDownloadAsync(metadata);
            var url = await tracked.GetPresignedDownloadUrlAsync(content.Bucket, safeKey, 300);
            await PutAsync(tracked, key, Eicar());
            using var http = new HttpClient();
            Assert.Equal("clean", await http.GetStringAsync(url));
            await Assert.ThrowsAsync<ArgumentException>(() => scanner.PrepareDownloadAsync(metadata));
        });
    }

    [Theory]
    [InlineData("after-head")]
    [InlineData("after-copy")]
    [InlineData("after-commit")]
    [InlineData("before-cleanup")]
    public async Task FailureInjectionAndFreshContextRecoverWithoutDeletingCommittedObjects(string phase)
    {
        using var real = Storage();
        var tracked = new TrackedObjectStorage(real);
        await TrackedObjectStorage.RunWithCleanupAsync(tracked, async () =>
        {
            var actor = Guid.NewGuid(); var now = DateTime.UtcNow;
            var ticket = Ticket.Create(actor, "Failure recovery", "Storage calls stay outside database transactions", TicketCategories.NET, now);
            var grant = AttachmentUploadGrant.CreatePending(ticket.Id, actor, "file.txt", 5, "text/plain", now.AddMinutes(15));
            await using (var setup = database.CreateContext()) { setup.Tickets.Add(ticket); setup.AttachmentUploadGrants.Add(grant); await setup.SaveChangesAsync(); }
            await PutAsync(tracked, grant.StorageKey, "clean"u8.ToArray());
            var injected = 0; var copies = 0;
            var storage = new Mock<IObjectStorageService>();
            storage.SetupGet(s => s.DefaultBucket).Returns(tracked.DefaultBucket);
            storage.SetupGet(s => s.DownloadExpirySeconds).Returns(300);
            storage.Setup(s => s.StatAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string bucket, string key, CancellationToken ct) =>
                {
                    var value = await tracked.StatAsync(bucket, key, ct);
                    if (phase == "after-head" && Interlocked.Exchange(ref injected, 1) == 0) throw new IOException("injected HEAD failure");
                    return value;
                });
            storage.Setup(s => s.CopyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string bucket, string source, string target, string etag, CancellationToken ct) =>
                {
                    await tracked.CopyAsync(bucket, source, target, etag, ct); Interlocked.Increment(ref copies);
                    if (phase == "after-copy" && Interlocked.Exchange(ref injected, 1) == 0) throw new IOException("injected copy response loss");
                });
            storage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string bucket, string key, CancellationToken ct) =>
                {
                    if (phase == "before-cleanup" && Interlocked.Exchange(ref injected, 1) == 0) throw new IOException("injected cleanup failure");
                    await tracked.DeleteAsync(bucket, key, ct);
                });
            var user = new Mock<ICurrentUser>(); user.SetupGet(u => u.IsAuthenticated).Returns(true); user.SetupGet(u => u.UserId).Returns(actor.ToString()); user.SetupGet(u => u.Roles).Returns(new[] { "Requester" });
            using var scanner = new ClamAvAttachmentScanner(tracked, Options.Create(new AttachmentScanningOptions { Host = content.ScannerHost, Port = content.ScannerPort }));
            async Task<TicketAttachmentDto> Confirm(bool loseCommitResponse)
            {
                var builder = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.ConnectionString);
                if (loseCommitResponse) builder.AddInterceptors(new LostAttachmentCommitInterceptor());
                await using var context = new ApplicationDbContext(builder.Options);
                var useCase = new ConfirmAttachmentUploadUseCase(new PostgresTicketQueries(context), new PostgresTicketAttachmentStore(context), storage.Object, user.Object, new SystemClock(), scanner);
                return await useCase.ExecuteAsync(new(ticket.Id, new(grant.FileName, grant.FileSizeBytes, grant.ContentType, grant.StorageKey)));
            }
            if (phase == "after-commit") await Assert.ThrowsAsync<IOException>(() => Confirm(true));
            else if (phase == "before-cleanup") await Confirm(false);
            else await Assert.ThrowsAsync<ServiceUnavailableException>(() => Confirm(false));
            var recovered = await Confirm(false);
            await using var verify = database.CreateContext();
            Assert.Equal(recovered.Id, (await verify.TicketAttachments.SingleAsync(value => value.TicketId == ticket.Id)).Id);
            Assert.Equal(phase == "after-copy" ? 2 : 1, copies);
            var objects = await tracked.ListAsync(tracked.DefaultBucket, $"tickets/{ticket.Id}/", null);
            Assert.Contains(objects.Objects, value => value.Key == recovered.StorageKey);
            var cleanupStore = new PostgresAttachmentReconciliationStore(verify);
            Assert.False(await cleanupStore.MayDeleteObjectAsync(recovered.StorageKey));
            // Chỉ giả lập tuổi object, giữ storage/DB/delete thật và không ngủ chờ retention.
            storage.Setup(s => s.ListAsync(tracked.DefaultBucket, "tickets/", null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StorageObjectPage(objects.Objects.Select(value => value with { LastModifiedUtc = DateTime.UtcNow.AddDays(-2) }).ToArray(), null));
            var reconciler = new ReconcileAttachmentsUseCase(cleanupStore, storage.Object);
            var cleaned = await reconciler.ExecuteAsync(new("tickets/", null, TimeSpan.FromDays(1)));
            Assert.Equal(phase == "after-copy" ? 1 : 0, cleaned.Deleted);
            Assert.NotNull(await tracked.StatAsync(tracked.DefaultBucket, recovered.StorageKey));
            Assert.Equal(0, (await reconciler.ExecuteAsync(new("tickets/", null, TimeSpan.FromDays(1)))).Failed);
            if (phase == "before-cleanup")
            {
                Assert.NotNull(await tracked.StatAsync(tracked.DefaultBucket, grant.StorageKey));
                Assert.True(await cleanupStore.MayDeleteObjectAsync(grant.StorageKey));
            }
        });
    }

    [Fact]
    public async Task ConditionalCopyAndReadRejectAChangedSource()
    {
        using var real = Storage();
        var tracked = new TrackedObjectStorage(real);
        await TrackedObjectStorage.RunWithCleanupAsync(tracked, async () =>
        {
            var key = $"uploads/pending/{Guid.NewGuid()}";
            await PutAsync(tracked, key, "clean"u8.ToArray());
            var original = (await tracked.StatAsync(content.Bucket, key))!;
            await PutAsync(tracked, key, "other"u8.ToArray());
            await Assert.ThrowsAsync<ArgumentException>(() => tracked.CopyAsync(content.Bucket, key, $"tickets/{Guid.NewGuid()}/copy", original.ETag));
            var error = await Assert.ThrowsAsync<Amazon.S3.AmazonS3Exception>(() => tracked.ReadAsync(content.Bucket, key, original.ETag, 10485760));
            Assert.Equal(HttpStatusCode.PreconditionFailed, error.StatusCode);
            var current = (await tracked.StatAsync(content.Bucket, key))!;
            await Assert.ThrowsAsync<ArgumentException>(() => tracked.ReadAsync(content.Bucket, key, current.ETag, 4));
        });
    }

    private R2ObjectStorageService Storage()
    {
        var options = new R2Options();
        Configure(options);
        return new R2ObjectStorageService(Options.Create(options), NullLogger<R2ObjectStorageService>.Instance);
    }

    private void Configure(R2Options options)
    {
        options.Endpoint = content.Options.Endpoint;
        options.Bucket = content.Options.Bucket;
        options.AccessKeyId = content.Options.AccessKeyId;
        options.SecretAccessKey = content.Options.SecretAccessKey;
        options.UploadExpirySeconds = 900;
        options.DownloadExpirySeconds = 300;
    }

    private async Task PutAsync(TrackedObjectStorage tracked, string key, byte[] bytes)
    {
        tracked.Track(content.Bucket, key);
        using var data = new MemoryStream(bytes);
        await content.Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = content.Bucket,
            Key = key,
            InputStream = data,
            ContentType = "text/plain",
            DisablePayloadSigning = true
        });
    }

    // Chuỗi fixture được ghép trong RAM, không ghi mẫu antivirus ra filesystem của máy chủ.
    private static byte[] Eicar() => Encoding.ASCII.GetBytes(string.Concat(new[] { "X5O!P%@AP[4", "\\PZX54(P^)7CC)7}$", "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*" }));
}
