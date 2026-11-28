using System.Linq.Expressions;
using ServiceDesk.Modules.Ticketing.Domain;

namespace ServiceDesk.Modules.Ticketing.Infrastructure;

/// <summary>
/// Điều kiện lọc hàng đợi theo SLA, dịch được sang SQL. Phải khớp <see cref="SlaEvaluator"/>
/// (kiểm bằng test đối chiếu hàng đợi). Mỗi điều kiện chỉ viết một lần; các bộ lọc ghép chúng lại.
/// </summary>
internal static class TicketSlaFilters
{
    /// <summary>Phiếu có SLA và ít nhất một đồng hồ đã vi phạm tại <paramref name="at"/>.</summary>
    public static Expression<Func<Ticket, bool>> Breached(DateTime at) => ticket =>
        ticket.FirstResponseBreached ||
        ticket.ResolutionBreached ||
        (ticket.FirstRespondedAt != null && ticket.FirstResponseTargetMinutes.HasValue && ticket.FirstRespondedAt.Value > ticket.CreatedAt.AddMinutes(ticket.FirstResponseTargetMinutes.Value)) ||
        (ticket.FirstRespondedAt == null && ticket.FirstResponseTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled && ticket.Status != TicketStatus.Closed && at > ticket.CreatedAt.AddMinutes(ticket.FirstResponseTargetMinutes.Value)) ||
        ((ticket.Status == TicketStatus.Resolved || ticket.Status == TicketStatus.Closed || ticket.Status == TicketStatus.PendingUser || ticket.Status == TicketStatus.PendingExternal) &&
         ticket.ResolutionTargetMinutes.HasValue && (ticket.CreatedAt + ticket.ResolutionAccumulatedDuration) > ticket.CreatedAt.AddMinutes(ticket.ResolutionTargetMinutes.Value)) ||
        (ticket.ResolutionSegmentStartedAt != null && ticket.ResolutionTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled && (at + ticket.ResolutionAccumulatedDuration) > ticket.ResolutionSegmentStartedAt.Value.AddMinutes(ticket.ResolutionTargetMinutes.Value));

    /// <summary>Ít nhất một đồng hồ còn chạy hoặc đang tạm dừng nằm trong khoảng 0,75T ≤ E ≤ T.</summary>
    public static Expression<Func<Ticket, bool>> HasClockAtRisk(DateTime at) => ticket =>
        (ticket.FirstRespondedAt == null && ticket.FirstResponseTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled && ticket.Status != TicketStatus.Closed &&
         at >= ticket.CreatedAt.AddMinutes(ticket.FirstResponseTargetMinutes.Value * 0.75) &&
         at <= ticket.CreatedAt.AddMinutes(ticket.FirstResponseTargetMinutes.Value)) ||
        ((ticket.Status == TicketStatus.PendingUser || ticket.Status == TicketStatus.PendingExternal) && ticket.ResolutionTargetMinutes.HasValue &&
         (ticket.CreatedAt + ticket.ResolutionAccumulatedDuration) >= ticket.CreatedAt.AddMinutes(ticket.ResolutionTargetMinutes.Value * 0.75) &&
         (ticket.CreatedAt + ticket.ResolutionAccumulatedDuration) <= ticket.CreatedAt.AddMinutes(ticket.ResolutionTargetMinutes.Value)) ||
        (ticket.ResolutionSegmentStartedAt != null && ticket.ResolutionTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled &&
         (at + ticket.ResolutionAccumulatedDuration) >= ticket.ResolutionSegmentStartedAt.Value.AddMinutes(ticket.ResolutionTargetMinutes.Value * 0.75) &&
         (at + ticket.ResolutionAccumulatedDuration) <= ticket.ResolutionSegmentStartedAt.Value.AddMinutes(ticket.ResolutionTargetMinutes.Value));

    /// <summary>Ít nhất một đồng hồ còn chạy hoặc đang tạm dừng có E &lt; 0,75T.</summary>
    public static Expression<Func<Ticket, bool>> HasClockOnTrack(DateTime at) => ticket =>
        (ticket.FirstRespondedAt == null && ticket.FirstResponseTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled && ticket.Status != TicketStatus.Closed &&
         at < ticket.CreatedAt.AddMinutes(ticket.FirstResponseTargetMinutes.Value * 0.75)) ||
        ((ticket.Status == TicketStatus.PendingUser || ticket.Status == TicketStatus.PendingExternal) && ticket.ResolutionTargetMinutes.HasValue &&
         (ticket.CreatedAt + ticket.ResolutionAccumulatedDuration) < ticket.CreatedAt.AddMinutes(ticket.ResolutionTargetMinutes.Value * 0.75)) ||
        (ticket.ResolutionSegmentStartedAt != null && ticket.ResolutionTargetMinutes.HasValue && ticket.Status != TicketStatus.Cancelled &&
         (at + ticket.ResolutionAccumulatedDuration) < ticket.ResolutionSegmentStartedAt.Value.AddMinutes(ticket.ResolutionTargetMinutes.Value * 0.75));

    /// <summary>Áp bộ lọc theo tên trạng thái SLA; "All" hoặc rỗng giữ nguyên truy vấn.</summary>
    public static IQueryable<Ticket> Apply(IQueryable<Ticket> query, string? slaStatus, DateTime at)
    {
        if (string.IsNullOrWhiteSpace(slaStatus) || Is("All")) return query;

        var applicable = query.Where(ticket => ticket.IsSlaApplicable);
        if (Is("Breached")) return applicable.Where(Breached(at));
        if (Is("AtRisk")) return applicable.Where(Not(Breached(at))).Where(HasClockAtRisk(at));
        if (Is("OnTrack")) return applicable.Where(Not(Breached(at))).Where(Not(HasClockAtRisk(at))).Where(HasClockOnTrack(at));
        throw new ArgumentException("slaStatus must be one of All, OnTrack, AtRisk, Breached");

        bool Is(string name) => string.Equals(slaStatus, name, StringComparison.OrdinalIgnoreCase);
    }

    private static Expression<Func<Ticket, bool>> Not(Expression<Func<Ticket, bool>> predicate) =>
        Expression.Lambda<Func<Ticket, bool>>(Expression.Not(predicate.Body), predicate.Parameters);
}
