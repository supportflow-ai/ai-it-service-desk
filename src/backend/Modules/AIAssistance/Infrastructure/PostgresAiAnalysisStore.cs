using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.SharedKernel.Application;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

/// <summary>
/// Lưu analysis và quyết định HITL bằng DbContext dùng chung theo scope, nên lệnh ghi phiếu của Ticketing gọi
/// trong <see cref="DecideAsync{TResult}"/> tham gia cùng giao dịch PostgreSQL.
/// Thứ tự khóa: analysis trước, phiếu sau. Lệnh phiếu khác không khóa analysis nên không tạo vòng chờ.
/// </summary>
internal sealed class PostgresAiAnalysisStore(DbContext context) : IAiAnalysisStore, IAiPerformanceReportReader
{
    public async Task AddAsync(AIAnalysis analysis, CancellationToken cancellationToken = default)
    {
        context.Set<AIAnalysis>().Add(analysis);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task AddReplacingPendingAsync(AIAnalysis analysis, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", cancellationToken);
        var locked = await context.Database.SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM public.ai_analyses WHERE ticket_id = {analysis.TicketId} ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
        List<AIAnalysis> previous = locked.Count == 0
            ? []
            : await context.Set<AIAnalysis>().Where(value => locked.Contains(value.Id)).Include(value => value.Suggestions)
                .ToListAsync(cancellationToken);
        foreach (var suggestion in previous.SelectMany(value => value.Suggestions)) suggestion.MarkExpired();

        context.Set<AIAnalysis>().Add(analysis);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task<AIAnalysis?> GetLatestAsync(Guid ticketId, CancellationToken cancellationToken = default) =>
        context.Set<AIAnalysis>().AsNoTracking()
            .Include(analysis => analysis.Suggestions)
            .Where(analysis => analysis.TicketId == ticketId)
            .OrderByDescending(analysis => analysis.CreatedAt).ThenByDescending(analysis => analysis.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<AiPerformanceReportDto> GetPerformanceReportAsync(
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken = default)
    {
        var query = context.Set<AIAnalysis>().AsNoTracking().AsQueryable();
        var effectiveFrom = fromUtc.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(fromUtc.Value, DateTimeKind.Utc))
            : toUtc.HasValue
                ? (DateTimeOffset?)null
                : DateTimeOffset.UtcNow.AddDays(-90);
        if (effectiveFrom.HasValue)
            query = query.Where(a => a.CreatedAt >= effectiveFrom.Value);
        if (toUtc.HasValue)
            query = query.Where(a => a.CreatedAt <= new DateTimeOffset(DateTime.SpecifyKind(toUtc.Value, DateTimeKind.Utc)));

        var scores = query
            .Select(a => new
            {
                a.Outcome,
                a.Decision,
                CategoryScore = a.Suggestions
                    .Where(s => s.Type == SuggestionType.Category)
                    .Select(s => s.ModelScore)
                    .FirstOrDefault()
            });

        var aggregates = await scores.GroupBy(row => row.CategoryScore == null
                ? "Unknown"
                : row.CategoryScore < ConfidencePolicy.LowThreshold
                    ? "Low"
                    : row.CategoryScore < ConfidencePolicy.HighThreshold ? "Medium" : "High")
            .Select(group => new
            {
                Band = group.Key,
                Total = group.Count(),
                Succeeded = group.Sum(row => row.Outcome == TriageOutcome.Success ? 1 : 0),
                Accepted = group.Sum(row => row.Decision == SuggestionDecision.Accepted ? 1 : 0),
                Overridden = group.Sum(row => row.Decision == SuggestionDecision.Overridden ? 1 : 0),
                Rejected = group.Sum(row => row.Decision == SuggestionDecision.Rejected ? 1 : 0),
                Pending = group.Sum(row => row.Decision == SuggestionDecision.Pending ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        var succeeded = aggregates.Sum(band => band.Succeeded);
        var byBand = aggregates
            .Select(band => new AiConfidenceBandMetricDto(band.Band, band.Total, band.Accepted,
                band.Overridden, band.Rejected, band.Pending))
            .ToArray();

        return AiPerformanceReportDto.FromBandAggregates(succeeded, byBand);
    }

    public async Task<TResult> DecideAsync<TResult>(
        Guid ticketId,
        Guid analysisId,
        Func<AIAnalysis?, Task<TResult>> decide,
        CancellationToken cancellationToken = default)
    {
        // Mọi lỗi hoặc hủy yêu cầu hủy giao dịch khi dispose: phiếu, audit và quyết định cùng rollback.
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", cancellationToken);
            // ToListAsync giữ nguyên câu lệnh lấy khóa, không bọc vào truy vấn con.
            var locked = await context.Database.SqlQuery<Guid>(
                    $"SELECT id AS \"Value\" FROM public.ai_analyses WHERE id = {analysisId} AND ticket_id = {ticketId} FOR UPDATE")
                .ToListAsync(cancellationToken);
            // Đọc sau khi có khóa (READ COMMITTED) để thấy quyết định đã commit của giao dịch trước.
            var analysis = locked.Count == 0
                ? null
                : await context.Set<AIAnalysis>().Include(value => value.Suggestions)
                    .SingleAsync(value => value.Id == analysisId, cancellationToken);

            var result = await decide(analysis);

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception) when (exception.GetBaseException() is PostgresException
               { SqlState: PostgresErrorCodes.LockNotAvailable })
        {
            throw new TriageDecisionInProgressException(exception);
        }
    }
}

/// <summary>Quyết định khác trên cùng analysis đang giữ khóa → 503 kèm Retry-After.</summary>
internal sealed class TriageDecisionInProgressException(Exception inner)
    : RetryLaterException("Kết quả phân tích này đang được xử lý, hãy thử lại.", inner);
