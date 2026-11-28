using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Moq;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Modules.Ticketing.Infrastructure;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class CommentAndReportRegressionTests(TicketIdempotencyPostgresFixture fixture)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    private async Task<(HttpClient Client, Guid Ticket)> SeedAsync()
    {
        var admin = Guid.NewGuid();
        var client = fixture.First!.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await fixture.CreateTokenAsync(admin, "Admin"));
        var ticket = Ticket.Create(admin, "Regression", "Regression description long enough", TicketCategories.NET, DateTime.UtcNow);
        await using var db = fixture.CreateContext();
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        return (client, ticket.Id);
    }

    [Theory]
    [InlineData("internal-notes", "comments")]
    [InlineData("comments", "internal-notes")]
    public async Task SameTextOnTheOtherVisibilityIsStoredSeparately(string first, string second)
    {
        var (client, ticket) = await SeedAsync();
        using var owned = client;

        // Lần gửi thứ ba lặp lại lần thứ hai: vẫn phải được chống trùng trong cùng loại hiển thị.
        foreach (var route in new[] { first, second, second })
        {
            using var response = await client.PostAsJsonAsync($"/api/tickets/{ticket}/{route}", new { content = "Da kiem tra xong" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await using var db = fixture.CreateContext();
        var stored = await db.TicketComments.Where(c => c.TicketId == ticket).Select(c => c.IsInternal).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.Contains(true, stored);
        Assert.Contains(false, stored);
    }

    [Theory]
    [InlineData("comments")]
    [InlineData("internal-notes")]
    public async Task MissingContentIsRejectedAsBadRequest(string route)
    {
        var (client, ticket) = await SeedAsync();
        using var owned = client;

        using var response = await client.PostAsJsonAsync($"/api/tickets/{ticket}/{route}", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("sla-performance", "\"totalTickets\":1")]
    [InlineData("ticket-distribution", "\"NET\":1")]
    public async Task DateOnlyFiltersAreUtcDaysAndIncludeTheWholeLastDay(string report, string expected)
    {
        var (client, _) = await SeedAsync();
        using var owned = client;
        var team = SupportTeam.Create($"DATE_{Guid.NewGuid():N}", "Date filter team");
        var lateOnLastDay = new DateTime(2025, 3, 31, 23, 30, 0, DateTimeKind.Utc);
        await using (var db = fixture.CreateContext())
        {
            var ticket = Ticket.Create(Guid.NewGuid(), "Date", "Date filter regression ticket", TicketCategories.NET, lateOnLastDay);
            ticket.TransferToTeam(team.Id, "Route", false, lateOnLastDay);
            db.SupportTeams.Add(team);
            db.Tickets.Add(ticket);
            await db.SaveChangesAsync();
        }

        using var response = await client.GetAsync($"/api/reports/{report}?from=2025-03-31&to=2025-03-31&teamId={team.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ComplianceIgnoresNonSlaTicketsAndMttrIgnoresReopenedOnes()
    {
        var start = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
        var team = SupportTeam.Create($"MTTR_{Guid.NewGuid():N}", "Report formula team");
        Ticket Build(bool sla)
        {
            var ticket = Ticket.Create(Guid.NewGuid(), "Report", "Report formula regression ticket", TicketCategories.NET, start);
            ticket.TransferToTeam(team.Id, "Route", false, start);
            if (sla) ticket.InitializeSla(PrioritySlaTargets.GetFor(Priority.P3), start);
            return ticket;
        }
        var resolved = Build(sla: true);
        resolved.Claim(Guid.NewGuid(), start.AddMinutes(1));
        resolved.Resolve(start.AddMinutes(100));
        var breached = Build(sla: true);
        breached.EvaluateSlaBreach(start.AddDays(3));
        var reopened = Build(sla: true);
        reopened.Claim(Guid.NewGuid(), start.AddMinutes(1));
        reopened.Resolve(start.AddMinutes(200));
        reopened.Reopen(start.AddMinutes(201));
        var legacy = Build(sla: false);
        await using (var db = fixture.CreateContext())
        {
            db.SupportTeams.Add(team);
            db.Tickets.AddRange(resolved, breached, reopened, legacy);
            await db.SaveChangesAsync();
        }

        await using var fresh = fixture.CreateContext();
        var report = await new PostgresTicketReportQueries(fresh, Mock.Of<IAgentDirectory>())
            .GetSlaPerformanceAsync(new TicketReadScope.AllTickets(), null, null, team.Id);

        Assert.Equal(4, report.TotalTickets);
        // 3 phiếu có SLA, đúng 1 phiếu vi phạm cả hai đồng hồ.
        Assert.Equal(66.7, report.FirstResponseComplianceRate);
        Assert.Equal(66.7, report.ResolutionComplianceRate);
        Assert.Equal(100, report.AverageMttrMinutes);
    }
}
