using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Ticketing.Domain;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class HttpContractReviewTests(TicketIdempotencyPostgresFixture fixture)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    private const string FixturePassword = "Qa!StatusFixture47";

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"isActive\":null}")]
    [InlineData("{\"isActive\":\"false\"}")]
    [InlineData("{\"isActive\":0}")]
    public async Task MalformedStatusRequestsDoNotChangeAccountOrSession(string body)
    {
        var targetId = Guid.NewGuid();
        var targetToken = await fixture.CreateTokenAsync(targetId);
        var initial = await ReadStatusAsync(targetId);
        using var admin = await ActorAsync("Admin");
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await admin.PutAsync($"/api/users/{targetId}/status", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal(initial, await ReadStatusAsync(targetId));
        using var target = fixture.Second!.CreateClient();
        target.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", targetToken);
        using var profile = await target.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    [Fact]
    public async Task StatusRejectsNonAdminAndSelfDeactivation()
    {
        var adminId = Guid.NewGuid();
        using var admin = await ActorAsync("Admin", adminId);
        using var agent = await ActorAsync("Agent");
        var initial = await ReadStatusAsync(adminId);

        using var forbidden = await SetStatusAsync(agent, adminId, false);
        using var self = await SetStatusAsync(admin, adminId, false);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        Assert.Equal("application/json", self.Content.Headers.ContentType?.MediaType);
        var error = await self.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Array, error.GetProperty("errors").ValueKind);
        Assert.Equal(initial, await ReadStatusAsync(adminId));
    }

    [Fact]
    public async Task ConcurrentDeactivationCannotDisableBothActiveAdmins()
    {
        using var registration = fixture.First!.CreateClient();
        var firstId = (await RegisterAsync(registration)).UserId;
        var secondId = (await RegisterAsync(registration)).UserId;
        using var first = await ActorAsync("Admin", firstId);
        using var second = await ActorAsync("Admin", secondId, secondHost: true);
        await using (var db = fixture.CreateContext())
        {
            var roleId = await db.Roles.Where(role => role.Name == "Admin").Select(role => role.Id).SingleAsync();
            db.UserRoles.AddRange(
                new IdentityUserRole<string> { RoleId = roleId, UserId = firstId.ToString() },
                new IdentityUserRole<string> { RoleId = roleId, UserId = secondId.ToString() });
            await db.SaveChangesAsync();
        }

        var results = await Task.WhenAll(SetStatusAsync(first, secondId, false), SetStatusAsync(second, firstId, false));
        using var firstResponse = results[0];
        using var secondResponse = results[1];
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized);
        var firstStatus = await ReadStatusAsync(firstId);
        var secondStatus = await ReadStatusAsync(secondId);
        Assert.Single(new[] { firstStatus, secondStatus }, status => status.LockoutEnd == DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task ReactivationDoesNotRestoreRevokedAccessOrRefreshTokens()
    {
        using var first = fixture.First!.CreateClient();
        using var second = fixture.Second!.CreateClient();
        using var admin = await ActorAsync("Admin");
        var (targetId, email, session) = await RegisterAsync(first);

        first.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using var profile = await first.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        var initial = await ReadStatusAsync(targetId);

        using var disabled = await SetStatusAsync(admin, targetId, false);
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var locked = await ReadStatusAsync(targetId);
        Assert.Equal(DateTimeOffset.MaxValue, locked.LockoutEnd);
        Assert.NotEqual(initial.Stamp, locked.Stamp);
        using var oldAccess = await first.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldAccess.StatusCode);

        using var enabled = await SetStatusAsync(admin, targetId, true);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Null((await ReadStatusAsync(targetId)).LockoutEnd);
        using var login = await second.PostAsJsonAsync("/api/auth/login", new { email, password = FixturePassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var oldRefresh = await second.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = session.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefresh.StatusCode);
        using var replayedAccess = await first.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, replayedAccess.StatusCode);
    }

    [Fact]
    public async Task AiReportCurrentlyCountsAllTeamsEvenWhenTicketReadIsScoped()
    {
        var agentId = Guid.NewGuid();
        using var agent = await ActorAsync("Agent", agentId);
        using var admin = await ActorAsync("Admin");
        var requesterId = Guid.NewGuid();
        await fixture.CreateTokenAsync(requesterId);
        var now = DateTime.UtcNow;
        var assignedTeam = SupportTeam.Create("REPORT_A", "Nhóm kiểm thử A");
        var otherTeam = SupportTeam.Create("REPORT_B", "Nhóm kiểm thử B");
        var teamTicket = Ticket.Create(requesterId, "Ticket cùng đội", "Dữ liệu giả lập nhóm A", TicketCategories.NET, now);
        var foreignTicket = Ticket.Create(requesterId, "Ticket khác đội", "Dữ liệu giả lập nhóm B", TicketCategories.NET, now);
        var directTicket = Ticket.Create(requesterId, "Ticket được giao", "Dữ liệu giả lập phân công", TicketCategories.NET, now);
        teamTicket.TransferToTeam(assignedTeam.Id, "Dữ liệu kiểm thử", false, now);
        foreignTicket.TransferToTeam(otherTeam.Id, "Dữ liệu kiểm thử", false, now);
        directTicket.TransferToTeam(otherTeam.Id, "Dữ liệu kiểm thử", false, now);
        directTicket.Assign(agentId, now);
        await using (var db = fixture.CreateContext())
        {
            db.SupportTeams.AddRange(assignedTeam, otherTeam);
            db.SupportTeamMembers.Add(SupportTeamMember.Create(assignedTeam.Id, agentId));
            db.Tickets.AddRange(teamTicket, foreignTicket, directTicket);
            db.Set<AIAnalysis>().AddRange(new[] { teamTicket, foreignTicket, directTicket }
                .Select(ticket => AIAnalysis.CreateSucceeded(ticket.Id, 1, new string('a', 64), now)));
            await db.SaveChangesAsync();
        }

        using var inTeam = await agent.GetAsync($"/api/tickets/{teamTicket.Id}");
        using var outOfTeam = await agent.GetAsync($"/api/tickets/{foreignTicket.Id}");
        using var assigned = await agent.GetAsync($"/api/tickets/{directTicket.Id}");
        Assert.Equal(HttpStatusCode.OK, inTeam.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outOfTeam.StatusCode);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);

        // Ghi nhận hành vi hiện tại để duyệt chính sách. Phạm vi Agent đề xuất sẽ có hai phân tích.
        var agentReport = await agent.GetFromJsonAsync<AiPerformanceReportDto>("/api/reports/ai-performance");
        var adminReport = await admin.GetFromJsonAsync<AiPerformanceReportDto>("/api/reports/ai-performance");
        Assert.Equal(3, agentReport!.TotalAnalyses);
        Assert.Equal(3, adminReport!.TotalAnalyses);
    }

    private async Task<(Guid UserId, string Email, SessionResponse Session)> RegisterAsync(HttpClient client)
    {
        var email = $"status-{Guid.NewGuid():N}@test.invalid";
        using var response = await client.PostAsJsonAsync(
            "/api/auth/register", new { email, password = FixturePassword });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);
        await using var db = fixture.CreateContext();
        var id = await db.Users.Where(user => user.Email == email).Select(user => user.Id).SingleAsync();
        return (Guid.Parse(id), email, session);
    }

    private async Task<HttpClient> ActorAsync(string role, Guid? id = null, bool secondHost = false)
    {
        var token = await fixture.CreateTokenAsync(id ?? Guid.NewGuid(), role);
        var client = (secondHost ? fixture.Second : fixture.First)!.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static Task<HttpResponseMessage> SetStatusAsync(HttpClient client, Guid id, bool active) =>
        client.PutAsJsonAsync($"/api/users/{id}/status", new { isActive = active });

    private async Task<(DateTimeOffset? LockoutEnd, string? Stamp)> ReadStatusAsync(Guid userId)
    {
        await using var db = fixture.CreateContext();
        var status = await db.Users.Where(user => user.Id == userId.ToString())
            .Select(user => new { user.LockoutEnd, user.SecurityStamp })
            .SingleAsync();
        return (status.LockoutEnd, status.SecurityStamp);
    }

    private sealed record SessionResponse(string Token, string RefreshToken);
}
