using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Users;

public sealed record UpdateCurrentUserProfileCommand(string? FullName, string? PhoneNumber, string? AvatarUrl = null, bool ClearAvatar = false);

public interface IUpdateCurrentUserProfile
{
    Task<UserInfo?> ExecuteAsync(UpdateCurrentUserProfileCommand command, CancellationToken cancellationToken = default);
}

internal sealed class UpdateCurrentUserProfileUseCase(
    IUserProfileGateway accounts,
    ICurrentUser currentUser) : IUpdateCurrentUserProfile
{
    public async Task<UserInfo?> ExecuteAsync(UpdateCurrentUserProfileCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userId = AuthenticatedActor.RequireId(currentUser).ToString("D");

        if (command.PhoneNumber is not null)
        {
            var phone = command.PhoneNumber.Trim();
            if (phone.Length > 20)
            {
                throw new ArgumentException("Số điện thoại không được vượt quá 20 ký tự.");
            }
        }

        if (command.FullName is not null)
        {
            var name = command.FullName.Trim();
            if (name.Length > 100)
            {
                throw new ArgumentException("Họ tên không được vượt quá 100 ký tự.");
            }
        }

        if (command.ClearAvatar && command.AvatarUrl is not null)
            throw new ArgumentException("Không thể đặt và xóa avatar trong cùng yêu cầu.");

        if (command.AvatarUrl is not null)
        {
            if (command.AvatarUrl.Length == 0 || command.AvatarUrl.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
                !Uri.TryCreate(command.AvatarUrl, UriKind.Absolute, out var avatarUri) ||
                avatarUri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(avatarUri.Host) ||
                avatarUri.UserInfo.Length > 0 || avatarUri.AbsoluteUri.Length > 500)
                throw new ArgumentException("Avatar URL phải là địa chỉ HTTPS hợp lệ và không vượt quá 500 ký tự.");

            command = command with { AvatarUrl = avatarUri.AbsoluteUri };
        }

        return await accounts.UpdateProfileAsync(userId, command.FullName, command.PhoneNumber, command.AvatarUrl, command.ClearAvatar, cancellationToken);
    }
}
