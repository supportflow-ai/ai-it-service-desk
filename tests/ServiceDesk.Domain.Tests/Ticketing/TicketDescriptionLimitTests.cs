using ServiceDesk.Modules.Ticketing.Domain;
using Xunit;

namespace ServiceDesk.Domain.Tests.Ticketing;

public sealed class TicketDescriptionLimitTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

    private static Ticket Create(string description) =>
        Ticket.Create(Guid.NewGuid(), "Title", description, TicketCategories.NET, Now);

    [Fact]
    public void CreateAcceptsTheLimitAfterTrimmingAndRejectsOneMore()
    {
        Assert.Equal(10_000, Create("  " + new string('a', 10_000) + "  ").Description.Length);
        Assert.Throws<ArgumentException>(() => Create(new string('a', 10_001)));
    }

    [Fact]
    public void UpdateRejectsAnOverlongDescriptionWithoutMutating()
    {
        var ticket = Create("Original description");

        Assert.Throws<ArgumentException>(() => ticket.Update("New title", new string('a', 10_001), TicketCategories.VPN, Now.AddMinutes(1)));

        Assert.Equal("Title", ticket.Title);
        Assert.Equal("Original description", ticket.Description);
    }
}
