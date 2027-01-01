using ServiceDesk.Modules.Identity.Domain;

namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface IEmailVerificationGateway
{
    Task<bool> IssueAsync(string normalizedEmail, Guid codeId, DateTime now, CancellationToken cancellationToken);
    Task<bool> VerifyAsync(string normalizedEmail, string codeHash, DateTime now, CancellationToken cancellationToken);
    Task<EmailVerificationCode?> ClaimAsync(DateTime now, CancellationToken cancellationToken);
    Task<bool> PrepareDeliveryAsync(Guid id, Guid leaseId, string codeHash, string protectedCode, DateTime now,
        CancellationToken cancellationToken);
    Task<bool> RenewDeliveryAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken);
    Task CompleteDeliveryAsync(Guid id, Guid leaseId, DateTime now, CancellationToken cancellationToken);
    Task FailDeliveryAsync(Guid id, Guid leaseId, DateTime now, bool retry, string failureCode, CancellationToken cancellationToken);
}
