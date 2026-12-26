using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.SharedKernel.Application;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class TicketP0PostgresTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    private const string Password = "Test@1234";

    private async Task<(HttpClient Client, UserInfo User)> CreateActorAsync(string role = RoleNames.Requester)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
        var user = (await accounts.CreateRequesterAsync($"ticket-p0-{Guid.NewGuid():N}@test.invalid", Password, null, default)).User!;
        if (role != RoleNames.Requester)
        {
            Assert.True((await scope.ServiceProvider.GetRequiredService<IUserAdminGateway>()
                .AssignRolesAsync(user.UserId, [role], DateTime.UtcNow, default)).Succeeded);
            user = (await scope.ServiceProvider.GetRequiredService<IUserProfileGateway>().FindByIdAsync(user.UserId, default))!;
        }

        var token = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>().GenerateToken(user);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, user);
    }

    private static async Task<TicketDto> CreateTicketAsync(HttpClient client, string title, string category)
    {
        using var response = await client.PostAsJsonAsync("/api/tickets", new
        {
            title,
            description = $"Integration coverage for {title} ticket creation",
            categoryId = category
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TicketDto>())!;
    }

    [Fact]
    public async Task CategoryRoutingEndpoint_AcceptsOptionalAndCurrentRevision_AndRejectsStaleRevision()
    {
        var admin = await CreateActorAsync(RoleNames.Admin);
        using var client = admin.Client;
        var team = SupportTeam.Create($"routing-{Guid.NewGuid():N}", "Routing regression team");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SupportTeams.Add(team);
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SaveChangesAsync();
        }

        using var noRevision = await client.PutAsJsonAsync($"/api/support-teams/routing-rules/{TicketCategories.VPN}", new
        {
            supportTeamId = team.Id,
            isActive = true
        });
        Assert.Equal(HttpStatusCode.OK, noRevision.StatusCode);
        var first = await noRevision.Content.ReadFromJsonAsync<CategoryRoutingRuleDto>();
        Assert.NotNull(first);

        using var currentRevision = await client.PutAsJsonAsync($"/api/support-teams/routing-rules/{TicketCategories.VPN}", new
        {
            supportTeamId = team.Id,
            isActive = false,
            expectedRevision = first.Revision
        });
        Assert.Equal(HttpStatusCode.OK, currentRevision.StatusCode);

        using var staleRevision = await client.PutAsJsonAsync($"/api/support-teams/routing-rules/{TicketCategories.VPN}", new
        {
            supportTeamId = team.Id,
            isActive = true,
            expectedRevision = first.Revision
        });
        Assert.Equal(HttpStatusCode.Conflict, staleRevision.StatusCode);

        using var deleted = await client.DeleteAsync($"/api/support-teams/routing-rules/{TicketCategories.VPN}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var staleAfterDelete = await client.PutAsJsonAsync($"/api/support-teams/routing-rules/{TicketCategories.VPN}", new
        {
            supportTeamId = team.Id,
            isActive = true,
            expectedRevision = first.Revision
        });
        Assert.Equal(HttpStatusCode.Conflict, staleAfterDelete.StatusCode);
        var rules = await client.GetFromJsonAsync<CategoryRoutingRuleDto[]>("/api/support-teams/routing-rules");
        Assert.DoesNotContain(rules!, rule => rule.CategoryId == TicketCategories.VPN);
    }

    [Fact]
    public async Task SupportTeamUpdateAllowsOptionalRevisionAndRejectsStaleRevisionWithoutReactivation()
    {
        var admin = await CreateActorAsync(RoleNames.Admin);
        using var client = admin.Client;
        var team = SupportTeam.Create($"team-lww-{Guid.NewGuid():N}", "Revision regression team");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.SupportTeams.Add(team);
            await db.SaveChangesAsync();
        }

        using var withoutRevision = await client.PutAsJsonAsync($"/api/support-teams/{team.Id}", new
        {
            name = "Backward compatible update",
            isActive = true
        });
        Assert.Equal(HttpStatusCode.OK, withoutRevision.StatusCode);
        var first = (await withoutRevision.Content.ReadFromJsonAsync<SupportTeamDto>())!;

        using var currentRevision = await client.PutAsJsonAsync($"/api/support-teams/{team.Id}", new
        {
            name = "Current revision update",
            isActive = true,
            expectedRevision = first.Revision
        });
        Assert.Equal(HttpStatusCode.OK, currentRevision.StatusCode);
        var second = (await currentRevision.Content.ReadFromJsonAsync<SupportTeamDto>())!;
        Assert.True(second.Revision > first.Revision);

        using var deactivate = await client.PutAsJsonAsync($"/api/support-teams/{team.Id}", new
        {
            name = "Concurrent deactivation",
            isActive = false,
            expectedRevision = second.Revision
        });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        using var staleReactivation = await client.PutAsJsonAsync($"/api/support-teams/{team.Id}", new
        {
            name = "Stale reactivation",
            isActive = true,
            expectedRevision = second.Revision
        });
        Assert.Equal(HttpStatusCode.Conflict, staleReactivation.StatusCode);
        await using (var verify = factory.Services.CreateAsyncScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.SupportTeams.Where(value => value.Id == team.Id).Select(value => value.IsActive).SingleAsync());
        }

        using var missing = await client.PutAsJsonAsync($"/api/support-teams/{Guid.NewGuid()}", new
        {
            name = "Missing team",
            isActive = true,
            expectedRevision = second.Revision
        });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task SupportTeamCreateAndReadsReturnXminRevisionAndGuardNoOpUpdate()
    {
        var admin = await CreateActorAsync(RoleNames.Admin);
        using var client = admin.Client;
        using var created = await client.PostAsJsonAsync("/api/support-teams", new
        {
            code = $"team-rev-{Guid.NewGuid():N}",
            name = "Initial revision name"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var posted = (await created.Content.ReadFromJsonAsync<SupportTeamDto>())!;
        Assert.True(posted.Revision > 0);

        var listed = await client.GetFromJsonAsync<SupportTeamDto[]>("/api/support-teams");
        var listRevision = Assert.Single(listed!, value => value.Id == posted.Id).Revision;
        Assert.True(listRevision > 0);
        var detail = (await client.GetFromJsonAsync<SupportTeamDto>($"/api/support-teams/{posted.Id}"))!;
        Assert.True(detail.Revision > 0);

        using var secondCreated = await client.PostAsJsonAsync("/api/support-teams", new
        {
            code = $"team-get-rev-{Guid.NewGuid():N}",
            name = "GET revision team"
        });
        Assert.Equal(HttpStatusCode.Created, secondCreated.StatusCode);
        var secondPosted = (await secondCreated.Content.ReadFromJsonAsync<SupportTeamDto>())!;
        var secondDetail = (await client.GetFromJsonAsync<SupportTeamDto>($"/api/support-teams/{secondPosted.Id}"))!;
        using var firstPutFromGet = await client.PutAsJsonAsync($"/api/support-teams/{secondPosted.Id}", new
        {
            name = "GET revision accepted",
            isActive = true,
            expectedRevision = secondDetail.Revision
        });
        Assert.Equal(HttpStatusCode.OK, firstPutFromGet.StatusCode);
        Assert.True((await firstPutFromGet.Content.ReadFromJsonAsync<SupportTeamDto>())!.Revision > secondDetail.Revision);

        using var firstUpdate = await client.PutAsJsonAsync($"/api/support-teams/{posted.Id}", new
        {
            name = "Changed once",
            isActive = true,
            expectedRevision = posted.Revision
        });
        Assert.Equal(HttpStatusCode.OK, firstUpdate.StatusCode);
        var changed = (await firstUpdate.Content.ReadFromJsonAsync<SupportTeamDto>())!;
        Assert.True(changed.Revision > posted.Revision);

        using var restored = await client.PutAsJsonAsync($"/api/support-teams/{posted.Id}", new
        {
            name = posted.Name,
            isActive = posted.IsActive,
            expectedRevision = changed.Revision
        });
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        using var staleNoOp = await client.PutAsJsonAsync($"/api/support-teams/{posted.Id}", new
        {
            name = posted.Name,
            isActive = posted.IsActive,
            expectedRevision = posted.Revision
        });
        Assert.Equal(HttpStatusCode.Conflict, staleNoOp.StatusCode);
    }

    [Fact]
    public async Task TicketTimeline_TieBreaksByIdSupportsCursorAndClampsLimitTo200()
    {
        var actor = await CreateActorAsync();
        using var client = actor.Client;
        var ticket = await CreateTicketAsync(client, "Timeline tie paging", TicketCategories.HW);
        var timestamp = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Set<TicketComment>().AddRange(Enumerable.Range(0, 205).Select(index =>
                TicketComment.CreatePublic(ticket.Id, Guid.Parse(actor.User.UserId), "Timeline test", RoleNames.Requester,
                    $"timeline marker {index}", timestamp)));
            await db.SaveChangesAsync();
        }

        var timeline = await client.GetFromJsonAsync<TimelineItemDto[]>($"/api/tickets/{ticket.Id}/timeline?limit=500");
        Assert.NotNull(timeline);
        Assert.Equal(200, timeline.Length);
        var ordered = timeline.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArray();
        Assert.Equal(ordered.Select(item => item.Id), timeline.Select(item => item.Id));

        var cursor = timeline[10];
        var nextPage = await client.GetFromJsonAsync<TimelineItemDto[]>(
            $"/api/tickets/{ticket.Id}/timeline?beforeCreatedAt={Uri.EscapeDataString(cursor.CreatedAt.ToString("O"))}&beforeId={cursor.Id:D}&limit=2");
        Assert.NotNull(nextPage);
        Assert.Equal(2, nextPage.Length);
        Assert.All(nextPage, item => Assert.True(item.CreatedAt < cursor.CreatedAt ||
            item.CreatedAt == cursor.CreatedAt && item.Id.CompareTo(cursor.Id) < 0));
        using var incompleteCursor = await client.GetAsync($"/api/tickets/{ticket.Id}/timeline?beforeId={cursor.Id:D}");
        Assert.Equal(HttpStatusCode.BadRequest, incompleteCursor.StatusCode);
    }

    [Fact]
    public async Task TicketTimeline_CursorReturnsNearestPreviousItems()
    {
        var actor = await CreateActorAsync();
        using var client = actor.Client;
        var ticket = await CreateTicketAsync(client, "Timeline nearest cursor", TicketCategories.HW);
        var timestamps = Enumerable.Range(1, 5).Select(index => new DateTime(2026, 12, 20, 12, 0, index, DateTimeKind.Utc)).ToArray();
        TicketComment[] comments;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            comments = timestamps.Select((timestamp, index) => TicketComment.CreatePublic(
                ticket.Id, Guid.Parse(actor.User.UserId), "Timeline test", RoleNames.Requester, $"cursor-{index + 1}", timestamp)).ToArray();
            db.Set<TicketComment>().AddRange(comments);
            await db.SaveChangesAsync();
        }

        var page = await client.GetFromJsonAsync<TimelineItemDto[]>(
            $"/api/tickets/{ticket.Id}/timeline?beforeCreatedAt={Uri.EscapeDataString(timestamps[4].ToString("O"))}&beforeId={comments[4].Id:D}&limit=2");
        Assert.NotNull(page);
        Assert.Equal(["cursor-3", "cursor-4"], page.Select(item => item.Content).ToArray());
    }

    [Fact]
    public async Task TicketQueriesEscapeSearchAndKeepScopeAndDepartmentRoutingBoundaries()
    {
        var requester = await CreateActorAsync();
        using var requesterClient = requester.Client;
        var agent = await CreateActorAsync(RoleNames.Agent);
        using var agentClient = agent.Client;
        var foreignAgent = await CreateActorAsync(RoleNames.Agent);
        using var foreignAgentClient = foreignAgent.Client;

        Guid departmentId;
        Guid ownTeamId;
        Guid foreignTeamId;
        Guid inactiveTeamId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var department = Department.Create($"P0-{Guid.NewGuid():N}", "IT", null, DateTime.UtcNow);
            var ownTeam = SupportTeam.Create($"P0-{Guid.NewGuid():N}", "Own team");
            var foreignTeam = SupportTeam.Create($"P0-{Guid.NewGuid():N}", "Foreign team");
            var inactiveTeam = SupportTeam.Create($"P0-{Guid.NewGuid():N}", "Inactive team", isActive: false);
            departmentId = department.Id;
            ownTeamId = ownTeam.Id;
            foreignTeamId = foreignTeam.Id;
            inactiveTeamId = inactiveTeam.Id;
            context.Departments.Add(department);
            context.SupportTeams.AddRange(ownTeam, foreignTeam, inactiveTeam);
            context.SupportTeamMembers.Add(SupportTeamMember.Create(ownTeam.Id, Guid.Parse(agent.User.UserId)));
            context.UserProfiles.Add(UserProfile.Create(requester.User.UserId, department.Id, DateTime.UtcNow));
            await context.SaveChangesAsync();

            var routing = scope.ServiceProvider.GetRequiredService<ICategoryRoutingStore>();
            var now = DateTime.UtcNow;
            await routing.UpsertAsync(TicketCategories.VPN, ownTeam.Id, true, now, default);
            var rule = await routing.GetByCategoryIdAsync(TicketCategories.VPN);
            Assert.NotNull(rule);
            Assert.True(rule.Revision > 0);
            var expectedRevision = rule.Revision;
            await routing.UpsertAsync(TicketCategories.VPN, ownTeam.Id, true, now.AddSeconds(1), default, expectedRevision);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
                routing.UpsertAsync(TicketCategories.VPN, ownTeam.Id, false, now.AddSeconds(2), default, expectedRevision));
            await routing.UpsertAsync(TicketCategories.ACC, foreignTeam.Id, false, now, default);
            await routing.UpsertAsync(TicketCategories.NET, inactiveTeam.Id, true, now, default);
        }

        var routed = await CreateTicketAsync(requesterClient, "Active category route", TicketCategories.VPN);
        var inactiveRule = await CreateTicketAsync(requesterClient, "Inactive category rule", TicketCategories.ACC);
        var inactiveTeamRule = await CreateTicketAsync(requesterClient, "Inactive target team", TicketCategories.NET);
        Assert.Equal(ownTeamId, routed.SupportTeamId);
        Assert.Equal(SupportTeam.ManualTriageId, inactiveRule.SupportTeamId);
        Assert.Equal(SupportTeam.ManualTriageId, inactiveTeamRule.SupportTeamId);

        var literalSubmitted = await CreateTicketAsync(requesterClient, "Literal %_\\ first", TicketCategories.HW);
        var literalInProgress = await CreateTicketAsync(requesterClient, "Literal %_\\ second", TicketCategories.HW);
        _ = await CreateTicketAsync(requesterClient, "Literal AZZ\\ first", TicketCategories.HW);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inProgressTicket = await context.Tickets.SingleAsync(ticket => ticket.Id == literalInProgress.Id);
            inProgressTicket.Assign(Guid.Parse(foreignAgent.User.UserId), DateTime.UtcNow);
            await context.SaveChangesAsync();

            var crossTeam = await context.Tickets.SingleAsync(ticket => ticket.Id == routed.Id);
            crossTeam.Assign(Guid.Parse(foreignAgent.User.UserId), DateTime.UtcNow);
            await context.SaveChangesAsync();
            await context.Tickets.Where(ticket => ticket.Id == routed.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(ticket => ticket.SupportTeamId, foreignTeamId));
        }

        var escaped = Uri.EscapeDataString("%_\\");
        var submitted = await requesterClient.GetFromJsonAsync<PagedTicketResult>(
            $"/api/tickets/me?page=1&pageSize=10&query={escaped}&status={(int)TicketStatus.Submitted}");
        Assert.Equal(1, submitted!.TotalCount);
        var submittedTicket = Assert.Single(submitted.Items);
        Assert.Equal(literalSubmitted.Id, submittedTicket.Id);
        Assert.Equal(departmentId, submittedTicket.RequesterDepartmentId);

        var assigned = await requesterClient.GetFromJsonAsync<PagedTicketResult>(
            $"/api/tickets/me?page=1&pageSize=10&query={escaped}&status={(int)TicketStatus.Assigned}");
        Assert.Equal(1, assigned!.TotalCount);
        Assert.Equal(literalInProgress.Id, Assert.Single(assigned.Items).Id);

        var byForeignTeam = await agentClient.GetFromJsonAsync<PagedTicketResult>(
            $"/api/tickets/queue?page=1&pageSize=10&teamId={foreignTeamId}");
        var byForeignAssignee = await agentClient.GetFromJsonAsync<PagedTicketResult>(
            $"/api/tickets/queue?page=1&pageSize=10&assigneeId={foreignAgent.User.UserId}");
        Assert.Equal(0, byForeignTeam!.TotalCount);
        Assert.Equal(0, byForeignAssignee!.TotalCount);
        Assert.NotEqual(ownTeamId, inactiveTeamId);
    }
}
