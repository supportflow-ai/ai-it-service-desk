using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Auth;

public interface IIssueEmailVerification
{
    Task<bool> IssueAsync(string email, CancellationToken cancellationToken = default);
}

public interface IVerifyEmail
{
    Task<bool> ExecuteAsync(VerifyEmailRequest request, CancellationToken cancellationToken = default);
}

public interface IResendEmailVerification
{
    Task ResendAsync(string email, CancellationToken cancellationToken = default);
}

internal sealed class IssueEmailVerificationUseCase(IEmailVerificationGateway gateway, IClock clock) :
    IIssueEmailVerification, IResendEmailVerification
{
    public async Task<bool> IssueAsync(string email, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var normalized = email.Trim().ToLowerInvariant();
        var now = clock.UtcNow.UtcDateTime;
        var id = Guid.NewGuid();
        return await gateway.IssueAsync(normalized, id, now, cancellationToken);
    }

    public async Task ResendAsync(string email, CancellationToken cancellationToken = default)
    {
        _ = await IssueAsync(email, cancellationToken);
    }
}

internal sealed class VerifyEmailUseCase(IEmailVerificationGateway gateway, IOtpCodeProtector protector, IClock clock) : IVerifyEmail
{
    public Task<bool> ExecuteAsync(VerifyEmailRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Code))
            return Task.FromResult(false);
        var code = request.Code.Trim();
        if (code.Length != 6) return Task.FromResult(false);
        var email = request.Email.Trim().ToLowerInvariant();
        var hash = protector.Hash(email, "EmailVerification", code);
        return gateway.VerifyAsync(email, hash, clock.UtcNow.UtcDateTime, cancellationToken);
    }
}
