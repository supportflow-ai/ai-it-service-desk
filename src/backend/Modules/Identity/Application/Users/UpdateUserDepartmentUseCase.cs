using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.Identity.Application.Users;

public interface IUpdateUserDepartment
{
    Task ExecuteAsync(Guid targetUserId, UpdateUserDepartmentRequest request, CancellationToken cancellationToken = default);
}

internal sealed class UpdateUserDepartmentUseCase(
    IUserProfileGateway profiles,
    IDepartmentStore departments,
    ICurrentUser currentUser,
    IClock clock) : IUpdateUserDepartment
{
    public async Task ExecuteAsync(Guid targetUserId, UpdateUserDepartmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Admin)) throw new UnauthorizedAccessException();
        if (targetUserId == Guid.Empty) throw new ArgumentException("Target user ID is required.");
        if (request.DepartmentId == Guid.Empty) throw new ArgumentException("Department ID is required.");
        if (request.DepartmentId.HasValue && await departments.GetByIdAsync(request.DepartmentId.Value, cancellationToken) is null)
            throw new ArgumentException("Phòng ban không tồn tại.");

        if (!await profiles.UpdateDepartmentAsync(targetUserId.ToString(), request.DepartmentId, clock.UtcNow.UtcDateTime, cancellationToken))
            throw new KeyNotFoundException($"Không tìm thấy người dùng có mã {targetUserId}.");
    }
}
