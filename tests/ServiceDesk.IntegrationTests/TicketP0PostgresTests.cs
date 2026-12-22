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
