using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;
using ServiceDesk.Modules.AIAssistance.Domain;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class TicketAccessScopeTests(TicketIdempotencyPostgresFixture fixture)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    [Theory]
    [InlineData("Requester", HttpStatusCode.NotFound)]
    [InlineData("Agent", HttpStatusCode.NotFound)]
    [InlineData("Admin", HttpStatusCode.OK)]
    public async Task DetailDeniesUnrelatedRequesterAndAgentButAllowsAdmin(string role, HttpStatusCode expected)
    {
        using var owner = fixture.First!.CreateClient();
        var ownerIdentity = await RegisterAsync(owner);
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerIdentity.Token);
        using var created = await owner.PostAsJsonAsync("/api/tickets", new
        { title = "Scope verification", description = "Another requester's private ticket", categoryId = "NET" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticket = (await created.Content.ReadFromJsonAsync<TicketDto>())!;

        using var actor = fixture.Second!.CreateClient();
        var identity = await RegisterAsync(actor);
        if (role != "Requester")
        {
            await using var scope = fixture.Second.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(identity.User.UserId))!, role)).Succeeded);
            using var login = await actor.PostAsJsonAsync("/api/auth/login", new { email = identity.User.Email, password = "Test@1234" });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            identity = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        }
        actor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.Token);
        using var detail = await actor.GetAsync($"/api/tickets/{ticket.Id}");
        Assert.Equal(expected, detail.StatusCode);
        var list = await actor.GetFromJsonAsync<PagedTicketResult>("/api/tickets/me?page=1&pageSize=10");
        Assert.Equal(0, list!.TotalCount);
        Assert.Empty(list.Items);
    }

    [Fact]
    public async Task AgentScopeUnionsActiveTeamsAndDirectAssignmentAndRevokesOnNextRequest()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        var teamA = await AddTeamAsync(agentId, active: true);
        var teamB = await AddTeamAsync(agentId, active: true);
        var inactiveTeam = await AddTeamAsync(agentId, active: false);
        var first = await CreateTicketAsync(owner);
        var second = await CreateTicketAsync(owner);
        var inactive = await CreateTicketAsync(owner);
        var assigned = await CreateTicketAsync(owner);

        await using var context = fixture.CreateContext();
        foreach (var (id, team) in new[] { (first.Id, teamA), (second.Id, teamB), (inactive.Id, inactiveTeam), (assigned.Id, teamA) })
        {
            await context.Tickets.Where(ticket => ticket.Id == id)
                .ExecuteUpdateAsync(updates => updates.SetProperty(ticket => ticket.SupportTeamId, team));
        }
        var assignedTicket = await context.Tickets.SingleAsync(ticket => ticket.Id == assigned.Id);
        assignedTicket.Assign(agentId, DateTime.UtcNow);
        await context.SaveChangesAsync();

        await AssertTicketStatusAsync(agent, first.Id, HttpStatusCode.OK);
        await AssertTicketStatusAsync(agent, second.Id, HttpStatusCode.OK);
        await AssertTicketStatusAsync(agent, inactive.Id, HttpStatusCode.NotFound);
        var page = await agent.GetFromJsonAsync<PagedTicketResult>("/api/tickets/queue?pageSize=1");
        Assert.Equal(3, page!.TotalCount);
        Assert.Single(page.Items);

        await context.SupportTeamMembers.Where(member => member.UserId == agentId && member.TeamId == teamA)
            .ExecuteDeleteAsync();
        // Dùng lại cùng JWT, qua máy chủ thứ hai, ngay ở request tiếp theo.
        await AssertTicketStatusAsync(agent, first.Id, HttpStatusCode.NotFound);
        await AssertTicketStatusAsync(agent, assigned.Id, HttpStatusCode.OK);
        await AssertTicketStatusAsync(agent, second.Id, HttpStatusCode.OK);

        var queue = await agent.GetFromJsonAsync<PagedTicketResult>("/api/tickets/queue?pageSize=10");
        Assert.Equal(2, queue!.TotalCount);
        Assert.Equal(new[] { assigned.Id, second.Id }.Order(), queue.Items.Select(item => item.Id).Order());
        using var claim = await agent.PostAsync($"/api/tickets/{first.Id}/claim?expectedRevision={first.Revision}", null);
        Assert.Equal(HttpStatusCode.NotFound, claim.StatusCode);
        using var note = await agent.PostAsJsonAsync($"/api/tickets/{first.Id}/internal-notes", new { content = "Không thuộc phạm vi" });
        Assert.Equal(HttpStatusCode.NotFound, note.StatusCode);
        Assert.False(await context.TicketComments.AnyAsync(comment => comment.TicketId == first.Id));
    }

    [Fact]
    public async Task InternalNoteWithoutIdempotencyKeyUsesScopedTransactionAndHonorsMembershipRevocation()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        var teamId = await AddTeamAsync(agentId, active: true);
        var ticket = await CreateTicketAsync(owner);
        await using var context = fixture.CreateContext();
        await context.Tickets.Where(value => value.Id == ticket.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.SupportTeamId, teamId));

        using var authorized = await agent.PostAsJsonAsync($"/api/tickets/{ticket.Id}/internal-notes", new
        {
            content = "Scoped note without idempotency key"
        });
        Assert.Equal(HttpStatusCode.Created, authorized.StatusCode);
        Assert.True(await context.TicketComments.AnyAsync(value => value.TicketId == ticket.Id && value.IsInternal));

        await context.SupportTeamMembers.Where(value => value.TeamId == teamId && value.UserId == agentId).ExecuteDeleteAsync();
        using var revoked = await agent.PostAsJsonAsync($"/api/tickets/{ticket.Id}/internal-notes", new
        {
            content = "Denied after membership revocation"
        });
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(1, await context.TicketComments.CountAsync(value => value.TicketId == ticket.Id && value.IsInternal));
    }

    [Fact]
    public async Task MembershipRevocationWaitsForScopedTicketWriteAndCommentIsDeniedAfterRevocation()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        var teamId = await AddTeamAsync(agentId, active: true);
        var ticket = await CreateTicketAsync(owner);
        await using (var setup = fixture.CreateContext())
            await setup.Tickets.Where(value => value.Id == ticket.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(value => value.SupportTeamId, teamId));

        await using var scope = fixture.Second.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<ITicketWriter>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var locked = await writer.GetForUpdateAsync(ticket.Id, new TicketReadScope.AgentTickets(agentId), default);
        Assert.NotNull(locked);

        var revokeBackend = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoke = Task.Run(async () =>
        {
            await using var secondConnection = fixture.CreateContext();
            await secondConnection.Database.OpenConnectionAsync();
            var backendPid = await secondConnection.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            revokeBackend.SetResult(backendPid);
            await secondConnection.SupportTeamMembers.Where(value => value.TeamId == teamId && value.UserId == agentId)
                .ExecuteDeleteAsync();
        });
        var revokePid = await revokeBackend.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var lockWaitDeadline = DateTime.UtcNow.AddSeconds(5);
        var isBlocked = false;
        do
        {
            await using var monitor = fixture.CreateContext();
            isBlocked = await monitor.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1
                    FROM pg_stat_activity activity
                    JOIN pg_locks lock ON lock.pid = activity.pid
                    WHERE activity.pid = {revokePid}
                      AND activity.wait_event_type = 'Lock'
                      AND NOT lock.granted
                ) AS "Value"
                """).SingleAsync();
            if (isBlocked) break;
            await Task.Delay(25);
        } while (DateTime.UtcNow < lockWaitDeadline);
        Assert.True(isBlocked, "Membership DELETE never appeared as a PostgreSQL lock wait.");
        Assert.False(revoke.IsCompleted);
        await transaction.CommitAsync();
        await revoke.WaitAsync(TimeSpan.FromSeconds(5));

        using var deniedComment = await agent.PostAsJsonAsync($"/api/tickets/{ticket.Id}/comments", new
        {
            content = "Denied after concurrent membership revocation"
        });
        Assert.Equal(HttpStatusCode.NotFound, deniedComment.StatusCode);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.TicketComments.AnyAsync(value => value.TicketId == ticket.Id && value.Content == "Denied after concurrent membership revocation"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommentCommitsWhenNotificationInsertFails(bool withIdempotencyKey)
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        var ticket = await CreateTicketAsync(owner);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        await using (var setup = fixture.CreateContext())
            await setup.Tickets.Where(value => value.Id == ticket.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(value => value.AssignedToId, agentId));

        var suffix = Guid.NewGuid().ToString("N");
        var functionName = $"reject_notification_{suffix}";
        var triggerName = $"reject_notification_trigger_{suffix}";
        await using (var setup = fixture.CreateContext())
        {
#pragma warning disable EF1002
            await setup.Database.ExecuteSqlRawAsync($"""
                CREATE FUNCTION public.{functionName}() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = '23505', CONSTRAINT = 'ux_test_notification_failure', MESSAGE = 'simulated notification failure';
                END
                $fn$;
                CREATE TRIGGER {triggerName} BEFORE INSERT ON public.notifications
                FOR EACH ROW EXECUTE FUNCTION public.{functionName}();
                """);
            #pragma warning restore EF1002
        }
        try
        {
            var key = Guid.NewGuid().ToString();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/tickets/{ticket.Id}/comments")
            {
                Content = JsonContent.Create(new { content = $"Notification failure {suffix}" })
            };
            if (withIdempotencyKey) request.Headers.Add("Idempotency-Key", key);
            using var first = await agent.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            var firstComment = await first.Content.ReadFromJsonAsync<TimelineItemDto>();
            Assert.NotNull(firstComment);

            if (withIdempotencyKey)
            {
                using var replayRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/tickets/{ticket.Id}/comments")
                {
                    Content = JsonContent.Create(new { content = $"Notification failure {suffix}" })
                };
                replayRequest.Headers.Add("Idempotency-Key", key);
                using var replay = await agent.SendAsync(replayRequest);
                Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
                Assert.Equal(firstComment.Id, (await replay.Content.ReadFromJsonAsync<TimelineItemDto>())!.Id);
            }

            await using var verify = fixture.CreateContext();
            Assert.Equal(1, await verify.TicketComments.CountAsync(value => value.TicketId == ticket.Id && value.Content == $"Notification failure {suffix}"));
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
#pragma warning disable EF1002
            await cleanup.Database.ExecuteSqlRawAsync($"DROP TRIGGER {triggerName} ON public.notifications; DROP FUNCTION public.{functionName}();");
#pragma warning restore EF1002
        }
    }

    [Fact]
    public async Task TransferKeepsInternalNotesWithTicketAndMovesAccessToNewTeam()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var oldTeamAgent = fixture.Second!.CreateClient();
        using var newTeamAgent = fixture.First.CreateClient();
        using var directAgent = fixture.Second.CreateClient();
        using var admin = fixture.First.CreateClient();
        var oldAgentId = await SignInAgentAsync(oldTeamAgent);
        var newAgentId = await SignInAgentAsync(newTeamAgent);
        var directAgentId = await SignInAgentAsync(directAgent);
        await SignInAdminAsync(admin);
        var oldTeam = await AddTeamAsync(oldAgentId, active: true);
        var newTeam = await AddTeamAsync(newAgentId, active: true);
        var ticket = await CreateTicketAsync(owner);

        await using var context = fixture.CreateContext();
        await context.Tickets.Where(item => item.Id == ticket.Id)
            .ExecuteUpdateAsync(updates => updates.SetProperty(item => item.SupportTeamId, oldTeam));
        context.TicketComments.Add(TicketComment.CreateInternalNote(ticket.Id, oldAgentId,
            "Nhân viên nhóm cũ", RoleNames.Agent, "Ghi chú của nhóm cũ", DateTime.UtcNow));
        await context.SaveChangesAsync();
        var directTicket = await context.Tickets.SingleAsync(item => item.Id == ticket.Id);
        directTicket.Assign(directAgentId, DateTime.UtcNow);
        await context.SaveChangesAsync();

        await AssertInternalNoteVisibleAsync(oldTeamAgent, ticket.Id, expected: true);
        await AssertTicketStatusAsync(newTeamAgent, ticket.Id, HttpStatusCode.NotFound);

        // Chuyển nhóm: phiếu và ghi chú đi cùng nhau, không có cơ chế chia sẻ riêng.
        await context.Tickets.Where(item => item.Id == ticket.Id)
            .ExecuteUpdateAsync(updates => updates.SetProperty(item => item.SupportTeamId, newTeam));

        await AssertTicketStatusAsync(oldTeamAgent, ticket.Id, HttpStatusCode.NotFound);
        using var oldNote = await oldTeamAgent.PostAsJsonAsync($"/api/tickets/{ticket.Id}/internal-notes", new { content = "Không còn quyền" });
        Assert.Equal(HttpStatusCode.NotFound, oldNote.StatusCode);
        await AssertInternalNoteVisibleAsync(newTeamAgent, ticket.Id, expected: true);
        await AssertInternalNoteVisibleAsync(directAgent, ticket.Id, expected: true);
        await AssertInternalNoteVisibleAsync(admin, ticket.Id, expected: true);
        await AssertInternalNoteVisibleAsync(owner, ticket.Id, expected: false);
    }

    [Fact]
    public async Task DeactivatingTeamRevokesTeamAccessOnNextRequestButKeepsDirectAssignment()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        var team = await AddTeamAsync(agentId, active: true);
        var byTeam = await CreateTicketAsync(owner);
        var assigned = await CreateTicketAsync(owner);

        await using var context = fixture.CreateContext();
        await context.Tickets.Where(item => item.Id == byTeam.Id || item.Id == assigned.Id)
            .ExecuteUpdateAsync(updates => updates.SetProperty(item => item.SupportTeamId, team));
        var assignedTicket = await context.Tickets.SingleAsync(item => item.Id == assigned.Id);
        assignedTicket.Assign(agentId, DateTime.UtcNow);
        await context.SaveChangesAsync();
        await AssertTicketStatusAsync(agent, byTeam.Id, HttpStatusCode.OK);

        await context.SupportTeams.Where(item => item.Id == team)
            .ExecuteUpdateAsync(updates => updates.SetProperty(item => item.IsActive, false));

        // Cùng JWT, máy chủ khác, request kế tiếp.
        await AssertTicketStatusAsync(agent, byTeam.Id, HttpStatusCode.NotFound);
        await AssertTicketStatusAsync(agent, assigned.Id, HttpStatusCode.OK);
        var queue = await agent.GetFromJsonAsync<PagedTicketResult>("/api/tickets/queue?pageSize=10");
        Assert.Equal(new[] { assigned.Id }, queue!.Items.Select(item => item.Id));
    }

    private async Task AssertInternalNoteVisibleAsync(HttpClient client, Guid ticketId, bool expected)
    {
        var timeline = await client.GetFromJsonAsync<TimelineItemDto[]>($"/api/tickets/{ticketId}/timeline");
        Assert.Equal(expected, timeline!.Any(item => item.IsInternal));
    }

    [Theory]
    [InlineData(1, SuggestionDecision.Accepted)]
    [InlineData(2, SuggestionDecision.Overridden)]
    [InlineData(3, SuggestionDecision.Rejected)]
    public async Task ReleaseDecisionReplayOnSecondHostPreservesRevisionAndAudit(int decision, SuggestionDecision expected)
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var actor = await SignInAgentAsync(agent);
        var created = await CreateTicketAsync(owner);
        await using (var db = fixture.CreateContext())
        {
            var ticket = await db.Tickets.SingleAsync(t => t.Id == created.Id);
            ticket.Assign(actor, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        var path = $"/api/tickets/{created.Id}";
        var before = (await agent.GetFromJsonAsync<TicketDto>(path))!;
        Guid analysisId;
        await using (var db = fixture.CreateContext())
        {
            var ticket = await db.Tickets.SingleAsync(t => t.Id == created.Id);
            var analysis = AIAnalysis.CreateSucceeded(ticket.Id, before.Revision,
                InputHashComputer.Compute(ticket.Title, ticket.Description), DateTimeOffset.UtcNow);
            analysis.AddSuggestion(AISuggestion.Create(analysis.Id, SuggestionType.Category, "VPN", 0.9));
            analysis.AddSuggestion(AISuggestion.Create(analysis.Id, SuggestionType.Impact, "High", 0.8));
            analysis.AddSuggestion(AISuggestion.Create(analysis.Id, SuggestionType.Urgency, "High", 0.8));
            db.AiAnalyses.Add(analysis);
            await db.SaveChangesAsync();
            analysisId = analysis.Id;
        }
        var payload = new Dictionary<string, object>
        {
            ["analysisId"] = analysisId, ["decision"] = decision, ["expectedRevision"] = before.Revision
        };
        if (decision != 1) payload["reason"] = "Diễn tập phát hành";
        if (decision == 2)
        {
            payload["categoryId"] = "VPN";
            payload["impact"] = Impact.High;
            payload["urgency"] = Urgency.High;
        }
        using var other = fixture.First.CreateClient();
        other.DefaultRequestHeaders.Authorization = agent.DefaultRequestHeaders.Authorization;
        var revision = before.Revision;
        foreach (var client in new[] { agent, other })
        {
            using var response = await client.PostAsJsonAsync(path + "/triage/decision", payload);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var after = (await client.GetFromJsonAsync<TicketDto>(path))!;
            Assert.Equal(decision == 3, after.Revision == before.Revision);
            if (client == other) Assert.Equal(revision, after.Revision);
            revision = after.Revision;
            await using var db = fixture.CreateContext();
            var analysis = await db.AiAnalyses.SingleAsync(a => a.Id == analysisId);
            Assert.Equal(expected, analysis.Decision);
            Assert.Equal(actor, analysis.DecidedBy);
            Assert.Equal(decision == 3 ? 0 : 1, await db.TicketComments.CountAsync(c => c.TicketId == created.Id));
        }
        using var conflicting = await other.PostAsJsonAsync(path + "/triage/decision", new
        {
            analysisId, decision = decision == 3 ? 1 : 3, expectedRevision = before.Revision,
            reason = "Quyết định khác trên cùng kết quả"
        });
        Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);
        await using var verify = fixture.CreateContext();
        Assert.Equal(expected, (await verify.AiAnalyses.SingleAsync(a => a.Id == analysisId)).Decision);
        Assert.Equal(decision == 3 ? 0 : 1, await verify.TicketComments.CountAsync(c => c.TicketId == created.Id));
    }

    [Fact]
    public async Task StoredAnalysisIsReadableAfterNewHostAndOverrideReasonStaysInternal()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var admin = fixture.Second!.CreateClient();
        await SignInAdminAsync(admin);
        var ticket = await CreateTicketAsync(owner);
        Guid analysisId;
        await using (var context = fixture.CreateContext())
        {
            var row = await context.Tickets.SingleAsync(t => t.Id == ticket.Id);
            var analysis = AIAnalysis.CreateSucceeded(ticket.Id, ticket.Revision,
                InputHashComputer.Compute(row.Title, row.Description), DateTimeOffset.UtcNow);
            analysis.AddSuggestion(AISuggestion.Create(analysis.Id, SuggestionType.Category, "VPN", 0.9));
            context.AiAnalyses.Add(analysis);
            await context.SaveChangesAsync();
            analysisId = analysis.Id;
        }
        await using var restarted = new TicketIdempotencyPostgresFixture.Factory(fixture.ConnectionString);
        using var replica = restarted.CreateClient();
        replica.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        var view = await replica.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>($"/api/tickets/{ticket.Id}/triage");
        Assert.Equal(analysisId, view!["analysisId"]!.GetValue<Guid>());
        const string reason = "Dấu hiệu xâm nhập tài khoản - thông tin nội bộ";
        using var decision = await replica.PostAsJsonAsync($"/api/tickets/{ticket.Id}/triage/decision",
            new { analysisId, decision = 2, categoryId = "VPN", impact = Impact.High, urgency = Urgency.High, reason, expectedRevision = ticket.Revision });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        var after = await admin.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>($"/api/tickets/{ticket.Id}/triage");
        Assert.Equal("Overridden", after!["decisionStatus"]!.GetValue<string>());
        var publicTimeline = await owner.GetFromJsonAsync<TimelineItemDto[]>($"/api/tickets/{ticket.Id}/timeline");
        Assert.DoesNotContain(publicTimeline!, entry => entry.Content.Contains(reason));
        var internalTimeline = await admin.GetFromJsonAsync<TimelineItemDto[]>($"/api/tickets/{ticket.Id}/timeline");
        Assert.Contains(internalTimeline!, entry => entry.IsInternal && entry.Content.Contains(reason));
    }

    [Theory]
    [InlineData("remove", false)]
    [InlineData("deactivate", true)]
    [InlineData("transfer", true)]
    public async Task AiTriageChecksTeamScopeForReadsAndWritesAndRevokesImmediately(string revocation, bool lead)
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        using var agent = fixture.Second!.CreateClient();
        var agentId = await SignInAgentAsync(agent);
        var teamId = await AddTeamAsync(agentId, active: true);
        var ticket = await CreateTicketAsync(owner);
        await using var context = fixture.CreateContext();
        await context.SupportTeamMembers.Where(m => m.TeamId == teamId && m.UserId == agentId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.IsLead, lead));
        await context.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.SupportTeamId, teamId));

        // GET không tạo analysis và không tự gọi AI, qua cả hai máy chủ.
        var before = await context.AiAnalyses.CountAsync(a => a.TicketId == ticket.Id);
        using var read = await agent.GetAsync($"/api/tickets/{ticket.Id}/triage");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var requesterRead = await owner.GetAsync($"/api/tickets/{ticket.Id}/triage");
        Assert.Equal(HttpStatusCode.OK, requesterRead.StatusCode);
        var requesterJson = await requesterRead.Content.ReadAsStringAsync();
        Assert.DoesNotContain("categoryScore", requesterJson);
        Assert.DoesNotContain("analysisId", requesterJson);
        Assert.Equal(before, await context.AiAnalyses.CountAsync(a => a.TicketId == ticket.Id));
        using var analyze = await agent.PostAsync($"/api/tickets/{ticket.Id}/ai-analyze", null);
        Assert.Equal(HttpStatusCode.OK, analyze.StatusCode);

        if (revocation == "remove")
            await context.SupportTeamMembers.Where(m => m.TeamId == teamId && m.UserId == agentId).ExecuteDeleteAsync();
        else if (revocation == "deactivate")
            await context.SupportTeams.Where(t => t.Id == teamId).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsActive, false));
        else
            await context.Tickets.Where(t => t.Id == ticket.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.SupportTeamId, SupportTeam.ManualTriageId));

        using var deniedRead = await agent.GetAsync($"/api/tickets/{ticket.Id}/triage");
        using var deniedAnalyze = await agent.PostAsync($"/api/tickets/{ticket.Id}/ai-analyze", null);
        using var deniedDecision = await agent.PostAsJsonAsync($"/api/tickets/{ticket.Id}/triage/decision",
            new { decision = 2, impact = Impact.High, urgency = Urgency.High, reason = "Phân loại thủ công", expectedRevision = ticket.Revision });
        Assert.Equal(HttpStatusCode.NotFound, deniedRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deniedAnalyze.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deniedDecision.StatusCode);
        Assert.False(await context.TicketComments.AnyAsync(c => c.TicketId == ticket.Id));
    }

    private async Task SignInAdminAsync(HttpClient client)
    {
        var identity = await RegisterAsync(client);
        await using var scope = fixture.Second!.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(identity.User.UserId))!, RoleNames.Admin)).Succeeded);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = identity.User.Email, password = "Test@1234" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        SetToken(client, (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnershipDoesNotGrantInternalTimelineToAgentOutsideTeam(bool hasRequesterRole)
    {
        using var actor = fixture.Second!.CreateClient();
        await SignInAgentAsync(actor, hasRequesterRole);
        var ownTicket = await CreateTicketAsync(actor);
        await using var context = fixture.CreateContext();
        context.TicketComments.Add(TicketComment.CreateInternalNote(ownTicket.Id, Guid.NewGuid(),
            "Nhân viên kiểm thử", RoleNames.Admin, "Thông tin nội bộ", DateTime.UtcNow));
        await context.SaveChangesAsync();

        using var comment = await actor.PostAsJsonAsync($"/api/tickets/{ownTicket.Id}/comments", new { content = "Thông tin công khai" });
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        await AssertTicketStatusAsync(actor, ownTicket.Id, HttpStatusCode.OK);
        var ownDetail = await actor.GetFromJsonAsync<TicketDto>($"/api/tickets/{ownTicket.Id}");
        Assert.False(ownDetail!.AllowedActions!.Claim);
        Assert.True(ownDetail.AllowedActions.Cancel);
        var timeline = await actor.GetFromJsonAsync<TimelineItemDto[]>($"/api/tickets/{ownTicket.Id}/timeline");
        Assert.False(Assert.Single(timeline!).IsInternal);
        var queue = await actor.GetFromJsonAsync<PagedTicketResult>("/api/tickets/queue");
        Assert.DoesNotContain(queue!.Items, ticket => ticket.Id == ownTicket.Id);
    }

    [Fact]
    public async Task DetailAllowedActions_DistinguishesTeamLeadFromNonLeadTeamMember()
    {
        using var owner = fixture.First!.CreateClient();
        SetToken(owner, (await RegisterAsync(owner)).Token);
        var created = await CreateTicketAsync(owner);

        using var lead = fixture.Second!.CreateClient();
        var leadId = await SignInAgentAsync(lead);
        using var member = fixture.Second!.CreateClient();
        var memberId = await SignInAgentAsync(member);

        var teamId = await AddTeamAsync(leadId, active: true, isLead: true);
        await using var context = fixture.CreateContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.support_team_members (team_id, user_id, is_lead)
            VALUES ({teamId}, {memberId}, false);
            """);

        var ticketEntity = await context.Tickets.SingleAsync(t => t.Id == created.Id);
        await context.Tickets.Where(t => t.Id == created.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.SupportTeamId, teamId));
        await context.Entry(ticketEntity).ReloadAsync();
        ticketEntity.Claim(memberId, DateTime.UtcNow);
        await context.SaveChangesAsync();

        var leadDetail = await lead.GetFromJsonAsync<TicketDto>($"/api/tickets/{created.Id}");
        Assert.NotNull(leadDetail);
        Assert.Equal(teamId, leadDetail!.SupportTeamId);
        Assert.True(leadDetail.AllowedActions!.Resolve);
        Assert.True(leadDetail.AllowedActions.Pend);
        Assert.True(leadDetail.AllowedActions.Assign);
        Assert.True(leadDetail.AllowedActions.Transfer);

        var memberDetail = await member.GetFromJsonAsync<TicketDto>($"/api/tickets/{created.Id}");
        Assert.True(memberDetail!.AllowedActions!.Resolve);
        Assert.False(memberDetail.AllowedActions.Assign);
        Assert.False(memberDetail.AllowedActions.Transfer);

        using var peer = fixture.Second!.CreateClient();
        var peerId = await SignInAgentAsync(peer);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.support_team_members (team_id, user_id, is_lead)
            VALUES ({teamId}, {peerId}, false);
            """);

        var peerDetail = await peer.GetFromJsonAsync<TicketDto>($"/api/tickets/{created.Id}");
        Assert.False(peerDetail!.AllowedActions!.Resolve);
        Assert.False(peerDetail.AllowedActions.Pend);
        Assert.False(peerDetail.AllowedActions.Assign);
        Assert.False(peerDetail.AllowedActions.Transfer);
    }

    private async Task<Guid> SignInAgentAsync(HttpClient client, bool hasRequesterRole = true)
    {
        var identity = await RegisterAsync(client);
        await using var scope = fixture.Second!.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByIdAsync(identity.User.UserId))!;
        Assert.True((await users.AddToRoleAsync(user, RoleNames.Agent)).Succeeded);
        if (!hasRequesterRole)
            Assert.True((await users.RemoveFromRoleAsync(user, RoleNames.Requester)).Succeeded);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = identity.User.Email, password = "Test@1234" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.Equal(hasRequesterRole, auth.User.Roles.Contains(RoleNames.Requester));
        SetToken(client, auth.Token);
        return Guid.Parse(auth.User.UserId);
    }

    private async Task<Guid> AddTeamAsync(Guid agentId, bool active, bool isLead = false)
    {
        var id = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.support_teams ("Id", code, name, is_triage_queue, is_active)
            VALUES ({id}, {id.ToString("N")}, {"Nhóm kiểm thử"}, false, {active});
            INSERT INTO public.support_team_members (team_id, user_id, is_lead)
            VALUES ({id}, {agentId}, {isLead});
            """);
        return id;
    }

    private static async Task AssertTicketStatusAsync(HttpClient client, Guid id, HttpStatusCode expected)
    {
        foreach (var suffix in new[] { "", "/timeline", "/attachments" })
        {
            using var response = await client.GetAsync($"/api/tickets/{id}{suffix}");
            Assert.Equal(expected, response.StatusCode);
        }
    }

    private static async Task<TicketDto> CreateTicketAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/tickets", new
        { title = "Kiểm tra phạm vi", description = "Phiếu dùng để kiểm tra phạm vi đọc", categoryId = "NET" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TicketDto>())!;
    }

    private static void SetToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task<AuthResponse> RegisterAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/register",
            new { email = $"scope-{Guid.NewGuid()}@test.invalid", password = "Test@1234" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private sealed record AuthResponse(string Token, UserInfo User);
}
