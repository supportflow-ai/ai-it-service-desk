using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface ICreateAdminUser
{
    Task<AdminCreateUserResponse> ExecuteAsync(AdminCreateUserRequest request, CancellationToken cancellationToken = default);
}

internal sealed class CreateAdminUserUseCase(
    IUserAdminGateway accounts,
    IDepartmentStore departments,
    IPasswordResetQueue passwordResetQueue,
    ICurrentUser currentUser,
    IClock clock) : ICreateAdminUser
{
    public async Task<AdminCreateUserResponse> ExecuteAsync(AdminCreateUserRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Admin)) throw new UnauthorizedAccessException();

        var email = request.Email?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320 || !new EmailAddressAttribute().IsValid(email))
            throw new ArgumentException("Email không hợp lệ.");
        if (request.FullName is not null && request.FullName.Trim().Length > 100) throw new ArgumentException("Họ tên không được vượt quá 100 ký tự.");
        if (request.PhoneNumber is not null && request.PhoneNumber.Trim().Length > 20) throw new ArgumentException("Số điện thoại không được vượt quá 20 ký tự.");
        if (request.Roles is null || request.Roles.Count == 0)
            throw new ArgumentException("At least one role must be assigned.");

        var roles = new List<string>();
        foreach (var role in request.Roles)
        {
            var canonical = RoleNames.All.FirstOrDefault(known => string.Equals(known, role, StringComparison.OrdinalIgnoreCase));
            if (canonical is null) throw new ArgumentException($"Invalid role: {role}");
            if (!roles.Contains(canonical, StringComparer.Ordinal)) roles.Add(canonical);
        }
        if (request.DepartmentId == Guid.Empty) throw new ArgumentException("Department ID is required.");
        if (request.DepartmentId.HasValue && await departments.GetByIdAsync(request.DepartmentId.Value, cancellationToken) is null)
            throw new ArgumentException("Phòng ban không tồn tại.");

        var hasInitialPassword = !string.IsNullOrWhiteSpace(request.InitialPassword);
        if (!hasInitialPassword && !request.SendInvite)
            throw new ArgumentException("InitialPassword is required when SendInvite is false.");

        var account = await accounts.CreateAdminUserAsync(
            email,
            hasInitialPassword ? request.InitialPassword! : CreateTemporaryPassword(),
            request.FullName,
            request.PhoneNumber,
            roles,
            request.DepartmentId,
            hasInitialPassword,
            hasInitialPassword,
            actorId.ToString(),
            clock.UtcNow.UtcDateTime,
            cancellationToken);
        if (account.User is null) throw new ArgumentException(string.Join(" ", account.Errors));

        var inviteQueued = !hasInitialPassword && request.SendInvite &&
            await passwordResetQueue.EnqueueAsync(email.ToLowerInvariant(), cancellationToken);
        var user = account.User;
        return new AdminCreateUserResponse(user.UserId, user.Email, user.FullName, user.Roles.ToArray(), user.DepartmentId, inviteQueued);
    }

    private static string CreateTemporaryPassword() => "Aa1" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
