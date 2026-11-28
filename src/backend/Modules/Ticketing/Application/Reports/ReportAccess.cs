using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Reports;

/// <summary>Quy tắc dùng chung của các báo cáo: phạm vi dữ liệu theo người xem và cách hiểu khoảng thời gian.</summary>
internal static class ReportAccess
{
    public static async Task<TicketReadScope> RequireScopeAsync(
        ICurrentUser currentUser,
        ISupportTeamMembershipReader membershipReader,
        Guid? teamId,
        string forbiddenMessage,
        CancellationToken cancellationToken)
    {
        var actorId = TicketActor.RequireId(currentUser);
        if (!TicketPermissions.IsStaff(currentUser))
            throw new UnauthorizedAccessException(forbiddenMessage);
        if (TicketPermissions.IsAdmin(currentUser))
            return new TicketReadScope.AllTickets();
        if (teamId is { } requested && !(await membershipReader.GetTeamIdsAsync(actorId, cancellationToken)).Contains(requested))
            throw new UnauthorizedAccessException("Bạn không có quyền xem báo cáo của nhóm hỗ trợ này.");
        return new TicketReadScope.AgentTickets(actorId);
    }

    /// <summary>
    /// Giá trị không kèm múi giờ được hiểu là UTC. <c>to</c> không kèm múi giờ và đúng 00:00 (dạng chỉ có ngày)
    /// bao trọn ngày đó, tới microsecond cuối cùng (độ chính xác của PostgreSQL).
    /// </summary>
    public static (DateTime? From, DateTime? To) UtcRange(DateTime? from, DateTime? to)
    {
        if (to is { Kind: DateTimeKind.Unspecified } day && day.TimeOfDay == TimeSpan.Zero && day.Date < DateTime.MaxValue.Date)
            to = day.AddDays(1).AddTicks(-TimeSpan.TicksPerMicrosecond);
        return (AsUtc(from), AsUtc(to));
    }

    private static DateTime? AsUtc(DateTime? value) => value switch
    {
        { Kind: DateTimeKind.Unspecified } unspecified => DateTime.SpecifyKind(unspecified, DateTimeKind.Utc),
        { } known => known.ToUniversalTime(),
        null => null
    };
}
