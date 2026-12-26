namespace ServiceDesk.Modules.Ticketing.Application.Ports;

public interface ITicketTransactionScope
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken = default);
}
