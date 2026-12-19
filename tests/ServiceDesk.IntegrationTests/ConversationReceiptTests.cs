using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Modules.Ticketing.Infrastructure;
using ServiceDesk.Platform.Clock;
using ServiceDesk.Platform.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class ConversationReceiptTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task ColdTicketsRetainOnlyLiveReceiptsAfterSweeps()
    {
        await using var pg = new PostgreSqlBuilder(TestPostgresImages.PgVector17).Build();
        await pg.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(pg.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTime.UtcNow;
        var actor = Guid.NewGuid();
        var key = Guid.NewGuid();
        var items = new List<TicketComment>();
        for (var i = 0; i < 10; i++)
        {
            var ticket = Ticket.Create(actor, "Cold", "Cold ticket", "VPN", now);
            db.Tickets.Add(ticket);
            var note = TicketComment.CreateInternalNote(ticket.Id, actor, "Agent", "Agent", "same", now);
            items.Add(note);
            db.TicketComments.Add(note);
            for (var j = 0; j <= 100; j++)
                db.Set<ConversationReceipt>().Add(new ConversationReceipt
                {
                    ActorId = actor, TicketId = ticket.Id, Key = j == 0 ? key : Guid.NewGuid(),
                    IsInternal = true, CommentId = note.Id,
                    Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("same"u8)),
                    ExpiresAt = j == 0 ? now.AddHours(1) : now.AddMinutes(-j)
                });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var receipts = db.Set<ConversationReceipt>();
        output.WriteLine($"expired={await receipts.CountAsync(r => r.ExpiresAt <= now)} live={await receipts.CountAsync(r => r.ExpiresAt > now)}");
        await db.Database.OpenConnectionAsync();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "EXPLAIN " + PostgresReceiptPurge.Sql.Replace("{0}", "CURRENT_TIMESTAMP");
            await using var plan = await command.ExecuteReaderAsync();
            while (await plan.ReadAsync()) output.WriteLine(plan.GetString(0));
        }
        async Task<int> Sweep()
        {
            await using var other = new ApplicationDbContext(options);
            return await new PostgresReceiptPurge(other, new SystemClock()).RunBatchAsync(default);
        }
        async Task Replay(TicketComment item)
        {
            await using var other = new ApplicationDbContext(options);
            var store = new PostgresTicketTimelineStore(other, new PostgresTicketWriter(other), new SystemClock());
            var replay = await store.ExecuteOnceAsync(item.TicketId, actor, new TicketReadScope.AllTickets(),
                true, key, "same", _ => throw new InvalidOperationException("Unexpected insert"), default);
            Assert.Equal(item.Id, replay.Id);
        }
        var batches = Task.WhenAll(Sweep(), Sweep());
        await Task.WhenAll(items.Take(2).Select(Replay));
        Assert.All(await batches, count => Assert.Equal(250, count));
        Assert.Equal(510, await receipts.CountAsync());
        var monitor = new PostgresReceiptPurge(db, new SystemClock());
        var age = await monitor.OldestExpiredAgeAsync(default);
        Assert.True(age >= TimeSpan.FromMinutes(50));
        Assert.Equal(250, await Sweep());
        Assert.Equal(250, await Sweep());
        Assert.Equal(0, await Sweep());
        Assert.Null(await monitor.OldestExpiredAgeAsync(default));
        Assert.Equal(10, await receipts.CountAsync(r => r.ExpiresAt > now));
        Assert.Equal(10, await receipts.CountAsync());
    }

    [Fact]
    public async Task UpgradeAndRollbackPreserveLegacyConversationsAndWritesAreAtomic()
    {
        await using var pg = new PostgreSqlBuilder(TestPostgresImages.PgVector17).Build();
        await pg.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(pg.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        const string previous = "20261128152942_AddAttachmentConfirmationLease";
        await db.GetService<IMigrator>().MigrateAsync(previous);
        var actor = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var ticket = Ticket.Create(actor, "VPN", "Connection lost", "VPN", now);
        ticket.InitializeSla(PrioritySlaTargets.GetFor(Priority.P1), now);
        ticket.Claim(Guid.NewGuid(), now);
        ticket.MarkPending(TicketStatus.PendingUser, now);
        db.Tickets.Add(ticket);
        TicketComment Note() => TicketComment.CreateInternalNote(ticket.Id, actor, "Agent", "Agent", "same", now);
        db.TicketComments.Add(Note());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var key = Guid.NewGuid();

        async Task<Guid> Send(bool internalNote, bool fail = false)
        {
            await using var scope = new ApplicationDbContext(options);
            var store = new PostgresTicketTimelineStore(scope, new PostgresTicketWriter(scope), new SystemClock());
            var result = await store.ExecuteOnceAsync(ticket.Id, actor, new TicketReadScope.AllTickets(),
                internalNote, key, "same", async locked =>
                {
                    if (internalNote) return await store.AddAsync(Note());
                    locked.ResumeFromPending(DateTime.UtcNow);
                    TicketComment Public(string text) => TicketComment.CreatePublic(ticket.Id, actor, "Agent", "Agent", text, now);
                    var saved = await store.AddToOpenTicketAsync(Public("same"), locked, Public("audit"));
                    if (fail) throw new InvalidOperationException("Synthetic rollback");
                    return saved;
                }, default);
            return result.Id;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(false, true));
        Assert.Empty(await db.Set<ConversationReceipt>().ToListAsync());
        Assert.Equal(1, await db.TicketComments.CountAsync());
        Assert.Equal(TicketStatus.PendingUser, (await db.Tickets.AsNoTracking().SingleAsync()).Status);
        var publicIds = await Task.WhenAll(Send(false), Send(false));
        var notes = await Task.WhenAll(Send(true), Send(true));
        Assert.Single(publicIds.Distinct());
        Assert.Single(notes.Distinct());
        Assert.NotEqual(notes[0], publicIds[0]);
        Assert.Equal(2, await db.Set<ConversationReceipt>().CountAsync());
        Assert.Equal(4, await db.TicketComments.CountAsync());
        Assert.Equal(1, await db.TicketComments.CountAsync(c => c.Content == "audit"));
        Assert.Equal(TicketStatus.InProgress, (await db.Tickets.AsNoTracking().SingleAsync()).Status);
        await db.Set<ConversationReceipt>().ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, now.AddHours(-1)));
        Assert.NotEqual(notes[0], await Send(true));
        // Đường ghi không có khóa của ứng dụng cũ vẫn hoạt động trên schema mở rộng.
        db.TicketComments.Add(Note());
        await db.SaveChangesAsync();
        await db.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(6, await db.TicketComments.CountAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
