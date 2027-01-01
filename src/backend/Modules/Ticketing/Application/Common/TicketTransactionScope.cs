using ServiceDesk.Modules.Ticketing.Application.Ports;

namespace ServiceDesk.Modules.Ticketing.Application.Common;

internal static class TicketTransactionScope
{
    public static Task<T> RunAsync<T>(ITicketTransactionScope? scope, Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken) => scope is null ? action(cancellationToken) : scope.ExecuteAsync(action, cancellationToken);
}
