using System.Text.Json.Serialization;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public sealed record UpdateUserStatusRequest([property: JsonRequired] bool IsActive, string? Reason = null);

public interface IUpdateUserStatus
{
    Task<IdentityOperationResult> ExecuteAsync(Guid targetUserId, UpdateUserStatusRequest request, CancellationToken cancellationToken = default);
}

internal sealed class UpdateUserStatusUseCase(
    IUserAdminGateway accounts,
    ICurrentUser currentUser,
    IClock clock) : IUpdateUserStatus
{
    public async Task<IdentityOperationResult> ExecuteAsync(
        Guid targetUserId,
        UpdateUserStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = AuthenticatedActor.RequireId(currentUser);
        if (targetUserId == Guid.Empty)
            throw new ArgumentException("Target user ID is required.");
        if (!currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ quản trị viên mới có quyền thay đổi trạng thái tài khoản.");
        if (!request.IsActive && actorId == targetUserId)
            return IdentityOperationResult.Failed("Quản trị viên không thể tự vô hiệu hóa chính mình.");

        return await accounts.SetUserStatusAsync(
            targetUserId.ToString(),
            request.IsActive,
            clock.UtcNow.UtcDateTime,
            cancellationToken,
            actorId.ToString());
    }
}
