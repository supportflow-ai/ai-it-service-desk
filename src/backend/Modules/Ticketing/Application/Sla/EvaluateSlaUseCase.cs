using ServiceDesk.Modules.Ticketing.Application.Common;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Sla;

/// <summary>
/// Hợp đồng use case định kỳ quét và đánh giá vi phạm SLA cho các ticket đang hoạt động.
/// </summary>
public interface IEvaluateSla
{
    Task<SlaEvaluationResult> ExecuteAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Kết quả tổng hợp của một lần sweep đánh giá SLA.
/// </summary>
public sealed record SlaEvaluationResult(
    int ProcessedCount,
    int UpdatedCount,
    int ConflictCount,
    int FailedCount = 0)
{
    public string Outcome => FailedCount > 0
        ? FailedCount == ProcessedCount ? "Failure" : "PartialFailure"
        : ProcessedCount == 0 ? "NoWork" : "Success";
}

/// <summary>Lỗi ghi riêng một phiếu; adapter đã bỏ entity lỗi để batch tiếp tục an toàn.</summary>
internal sealed class SlaTicketWriteException(Exception inner) : Exception("Không thể ghi marker SLA của phiếu.", inner);

/// <summary>
/// Xử lý đánh giá vi phạm cam kết SLA cho các ticket:
/// - Quét qua các batch bằng Keyset pagination ổn định.
/// - Đánh giá từng đồng hồ tại thời điểm IClock.UtcNow hiện tại.
/// - Chỉ cập nhật khi trạng thái vi phạm thay đổi từ false sang true.
/// - Không để entity conflict làm hỏng quá trình xử lý các ticket tiếp theo.
/// </summary>
internal sealed class EvaluateSlaUseCase(
    ISlaEvaluationGateway gateway,
    IClock clock,
    int batchSize = EvaluateSlaUseCase.DefaultBatchSize,
    ISupportTeamMembershipReader? membershipReader = null,
    INotificationPublisher? notificationPublisher = null) : IEvaluateSla
{
    public const int DefaultBatchSize = 100;

    public async Task<SlaEvaluationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (batchSize is <= 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var now = clock.UtcNow.UtcDateTime;
        Guid? cursor = null;
        int processed = 0;
        int updated = 0;
        int conflicts = 0;
        int failed = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await gateway.GetActiveSlaTicketsBatchAsync(cursor, batchSize, cancellationToken);
            if (batch.Count == 0) break;
            var batchDispatches = new List<NotificationDispatch>();
            var teamLeadsByTeam = new Dictionary<Guid, IReadOnlyList<Guid>>();

            foreach (var ticket in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                cursor = ticket.Id;
                processed++;

                var frWasBreached = ticket.FirstResponseBreached;
                var resWasBreached = ticket.ResolutionBreached;
                var changed = ticket.EvaluateSlaBreach(now);
                var breachedMarkersSaved = false;
                if (changed)
                {
                    try
                    {
                        if (await gateway.UpdateBreachedMarkersAsync(ticket, cancellationToken))
                        {
                            updated++;
                            breachedMarkersSaved = true;
                        }
                        else conflicts++;
                    }
                    catch (SlaTicketWriteException)
                    {
                        failed++;
                    }
                }

                if (notificationPublisher is null || cancellationToken.IsCancellationRequested) continue;

                var breachedClocks = new List<string>(2);
                if (breachedMarkersSaved && !frWasBreached && ticket.FirstResponseBreached) breachedClocks.Add("first_response");
                if (breachedMarkersSaved && !resWasBreached && ticket.ResolutionBreached) breachedClocks.Add("resolution");

                var atRiskClocks = new List<string>(2);
                if (IsClockRunning(ticket.Status) && !ticket.FirstResponseBreached && !ticket.FirstRespondedAt.HasValue &&
                    ticket.FirstResponseTargetMinutes is { } firstResponseTarget &&
                    IsAtRisk(firstResponseTarget, ticket.GetFirstResponseElapsed(now)))
                    atRiskClocks.Add("first_response");
                if (IsClockRunning(ticket.Status) && ticket.ResolutionSegmentStartedAt.HasValue && !ticket.ResolutionBreached &&
                    ticket.ResolutionTargetMinutes is { } resolutionTarget &&
                    IsAtRisk(resolutionTarget, ticket.GetResolutionElapsed(now)))
                    atRiskClocks.Add("resolution");

                if (breachedClocks.Count == 0 && atRiskClocks.Count == 0) continue;
                var recipients = new HashSet<Guid>();
                if (ticket.AssignedToId is { } assigneeId) recipients.Add(assigneeId);
                if (ticket.SupportTeamId is { } teamId && membershipReader is not null)
                {
                    if (!teamLeadsByTeam.TryGetValue(teamId, out var teamLeads))
                    {
                        try
                        {
                            teamLeads = await membershipReader.GetActiveLeadUserIdsAsync(teamId, cancellationToken);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch
                        {
                            // Vẫn tiếp tục gửi cho Assignee nếu không đọc được Team Lead.
                            teamLeads = [];
                        }
                        teamLeadsByTeam.Add(teamId, teamLeads);
                    }
                    recipients.UnionWith(teamLeads);
                }

                var notifications = TicketNotificationHelper.BuildSlaBreached(ticket, breachedClocks, recipients)
                    .Concat(atRiskClocks.SelectMany(clockName =>
                        TicketNotificationHelper.BuildSlaAtRisk(ticket, clockName, recipients)))
                    .ToArray();
                batchDispatches.AddRange(notifications);
            }

            await TicketNotificationHelper.SafeEnqueueAsync(notificationPublisher, batchDispatches, cancellationToken);

            if (batch.Count < batchSize) break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new SlaEvaluationResult(processed, updated, conflicts, failed);
    }

    private static bool IsClockRunning(TicketStatus status) =>
        status is not (TicketStatus.PendingUser or TicketStatus.PendingExternal or TicketStatus.Resolved or TicketStatus.Closed or TicketStatus.Cancelled);

    private static bool IsAtRisk(int targetMinutes, TimeSpan elapsed)
    {
        if (targetMinutes <= 0) return false;
        var target = TimeSpan.FromMinutes(targetMinutes);
        return elapsed <= target && target - elapsed <= TimeSpan.FromTicks(target.Ticks / 5);
    }
}
