using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IUnlockUser
{
    Task<IdentityOperationResult> ExecuteAsync(Guid targetUserId, CancellationToken cancellationToken = default);
}

internal sealed class UnlockUserUseCase(
    IUserAdminGateway accounts,
    ICurrentUser currentUser) : IUnlockUser
{
    public async Task<IdentityOperationResult> ExecuteAsync(
        Guid targetUserId,
        CancellationToken cancellationToken = default)
    {
        var actorId = AuthenticatedActor.RequireId(currentUser);
        if (targetUserId == Guid.Empty)
            throw new ArgumentException("Target user ID is required.");
        if (!currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ quản trị viên mới có quyền mở khóa tài khoản.");

        return await accounts.UnlockUserAsync(targetUserId.ToString(), cancellationToken, actorId.ToString());
    }
}
