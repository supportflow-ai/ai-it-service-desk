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
public sealed class ConversationReceiptTests
{
    [Fact]
    public async Task UpgradeAndRollbackPreserveLegacyConversationsAndWritesAreAtomic()
    {
        await using var pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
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
