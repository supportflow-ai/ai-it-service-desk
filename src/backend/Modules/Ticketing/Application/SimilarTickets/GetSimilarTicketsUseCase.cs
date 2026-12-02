using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Ticketing.Application.SimilarTickets;

public sealed record GetSimilarTicketsQuery(Guid TicketId, int Limit = 5);

public interface IGetSimilarTickets
{
    Task<IReadOnlyList<TicketDto>> ExecuteAsync(GetSimilarTicketsQuery query, CancellationToken cancellationToken = default);
}

internal sealed class GetSimilarTicketsUseCase(
    ITicketQueries ticketQueries,
    ICurrentUser currentUser) : IGetSimilarTickets
{
    public async Task<IReadOnlyList<TicketDto>> ExecuteAsync(
        GetSimilarTicketsQuery query,
        CancellationToken cancellationToken = default)
    {
        var actorId = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Agent) && !currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới được xem phiếu tương tự.");

        var limit = Math.Clamp(query.Limit, 1, 10);
        TicketReadScope scope = currentUser.IsInRole(RoleNames.Admin)
            ? new TicketReadScope.AllTickets()
            : new TicketReadScope.AgentTickets(actorId, includeOwnTickets: true);
        var ticket = await ticketQueries.GetByIdAsync(query.TicketId, scope, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy vé hỗ trợ có mã {query.TicketId}.");

        var candidates = await ticketQueries.GetAgentQueueAsync(
            actorId,
            scope,
            status: null,
            categoryId: ticket.CategoryId,
            scope: null,
            priority: null,
            sortByPriority: false,
            page: 1,
            pageSize: 25,
            cancellationToken: cancellationToken);

        var tokens = Tokenize(ticket.Title);

        return candidates.Items
            .Where(item => item.Id != ticket.Id)
            .OrderByDescending(item => OverlapScore(tokens, Tokenize(item.Title)))
            .ThenByDescending(item => item.CreatedAt)
            .Take(limit)
            .ToArray();
    }

    private static HashSet<string> Tokenize(string text) =>
        text.Split([' ', '\t', '\r', '\n', ',', '.', ':', ';', '-', '_', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 2)
            .Select(token => token.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

    private static int OverlapScore(HashSet<string> source, HashSet<string> target) =>
        source.Count(target.Contains);
}
