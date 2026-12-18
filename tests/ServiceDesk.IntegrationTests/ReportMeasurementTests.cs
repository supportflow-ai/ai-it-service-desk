using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.AIAssistance.Infrastructure;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.Modules.Ticketing.Infrastructure;
using ServiceDesk.Platform.Persistence;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class ReportMeasurementTests(TicketIdempotencyPostgresFixture fixture, Xunit.Abstractions.ITestOutputHelper output)
    : IClassFixture<TicketIdempotencyPostgresFixture>
{
    [Fact]
    public async Task DistributionUsesOneSnapshot()
    {
        var at = new DateTime(2042, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        using var writer = fixture.CreateContext();
        var commands = 0;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, _ =>
            {
                if (++commands != 1) return;
                // Barrier after the first SELECT, before any other dimension can be read.
                writer.Tickets.Add(Ticket.Create(Guid.NewGuid(), "Report", "Concurrent update", "NET", at));
                writer.SaveChanges();
            }).Options);
        var reader = new PostgresTicketReportQueries(db, Mock.Of<IAgentDirectory>());
        var scope = new TicketReadScope.AllTickets();
        var first = await reader.GetDistributionAsync(scope, at, at, null);
        var times = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var current = await reader.GetDistributionAsync(scope, at, at, null);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Assert.Equal(1, current.ByStatus.Values.Sum());
        }
        times.Sort();
        output.WriteLine($"BENCH distribution p95={times[28]:F3}ms");
        Assert.Empty(first.ByStatus);
        Assert.Empty(first.ByPriority);
        Assert.Empty(first.ByCategory);
    }

    [Fact]
    public async Task ReportsIncludeBothDateBoundariesAndNullableScores()
    {
        var benchmark = Environment.GetEnvironmentVariable("REPORT_BENCHMARK") == "1";
        int[] sizes = benchmark ? [0, 1000, 10000] : [0, 20];
        foreach (var size in sizes)
        {
            var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(size);
            var end = start.AddHours(1);
            await using (var seed = fixture.CreateContext())
            {
                for (var i = 0; i < size; i++)
                {
                    var at = i % 2 == 0 ? start : end;
                    var ticket = Ticket.Create(Guid.NewGuid(), "Report", "Synthetic report test", "NET", at);
                    if (i % 3 != 0)
                    {
                        ticket.SetTriage(Impact.High, Urgency.High, at);
                        ticket.InitializeSla(PrioritySlaTargets.GetFor(Priority.P1), at);
                        if (i % 4 == 0)
                        {
                            ticket.Claim(Guid.NewGuid(), at.AddMinutes(1));
                            ticket.RecordFirstResponse(at.AddMinutes(1));
                            ticket.Resolve(at.AddMinutes(5));
                        }
                        ticket.EvaluateSlaBreach(at.AddDays(2));
                    }
                    seed.Tickets.Add(ticket);
                    var hash = InputHashComputer.Compute(ticket.Title, ticket.Description);
                    var ai = i % 5 == 0 ? AIAnalysis.CreateFailed(ticket.Id, 1, hash, at, "offline")
                        : AIAnalysis.CreateSucceeded(ticket.Id, 1, hash, at);
                    if (ai.Succeeded)
                    {
                        double? score = (i % 5) switch { 1 => null, 2 => 0.39, 3 => 0.4, _ => 0.75 };
                        ai.AddSuggestion(AISuggestion.Create(ai.Id, SuggestionType.Category, "NET", score));
                        if (i % 3 == 0) ai.RecordDecision(SuggestionDecision.Rejected, Guid.NewGuid(), at, "review");
                    }
                    seed.AiAnalyses.Add(ai);
                    if (i % 500 == 499)
                    {
                        await seed.SaveChangesAsync();
                        seed.ChangeTracker.Clear();
                    }
                }
                await seed.SaveChangesAsync();
            }

            var count = 0;
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.ConnectionString)
                .LogTo((id, _) => id == RelationalEventId.CommandExecuted, _ => count++).Options);
            var aiReader = new PostgresAiAnalysisStore(db);
            var slaReader = new PostgresTicketReportQueries(db, Mock.Of<IAgentDirectory>());
            var aiResult = await Measure("AI", () => aiReader.GetPerformanceReportAsync(start, end));
            var slaResult = await Measure("SLA", () => slaReader.GetSlaPerformanceAsync(new TicketReadScope.AllTickets(), start, end, null));
            Assert.Equal(size, slaResult.TotalTickets);
            Assert.Equal(size, aiResult.TotalAnalyses);
            Assert.Equal(size / 5, aiResult.FailedAnalyses);
            Assert.Equal(size, aiResult.ByConfidenceBand.Sum(b => b.Total));
            Assert.Equal(2 * size / 5, aiResult.ByConfidenceBand.Where(b => b.Band == "Unknown").Sum(b => b.Total));
            Assert.Equal(size / 2, slaResult.FirstResponseBreachedCount);
            Assert.Equal(size / 2, slaResult.ResolutionBreachedCount);
            Assert.Equal(size == 0 ? 0 : 5, slaResult.AverageMttrMinutes);
            Assert.Equal(size == 0 ? 0 : 1, slaResult.AverageMttaMinutes);

            async Task<T> Measure<T>(string label, Func<Task<T>> read)
            {
                var before = count;
                var result = await read();
                if (label == "SLA") Assert.Equal(1, count - before);
                output.WriteLine($"DATA {label} {size} {JsonSerializer.Serialize(result)}");
                if (!benchmark) return result;
                for (var i = 1; i < 5; i++) await read();
                var times = new double[30];
                count = 0;
                var bytes = GC.GetTotalAllocatedBytes(true);
                for (var i = 0; i < times.Length; i++)
                {
                    var begin = Stopwatch.GetTimestamp();
                    await read();
                    times[i] = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                }
                var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
                Array.Sort(times);
                output.WriteLine($"BENCH {label} {size} sql={count / 30} bytes={allocated / 30} p95={times[28]:F3}");
                return result;
            }
        }
    }
}
