using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Security;

namespace ServiceDesk.Modules.Identity.Infrastructure.Accounts;

internal sealed class UserProfileGateway(UserManager<IdentityUser> users, DbContext context) : IUserProfileGateway
{
    public async Task<UserInfo?> FindByIdAsync(string userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        return user is null ? null : await IdentityAccountHelpers.ToUserAsync(users, user);
    }

    public async Task<IdentityOperationResult> ChangePasswordAsync(
        string userId,
        string currentPassword,
        string newPassword,
        DateTime revokeSessionsAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null)
        {
            return IdentityOperationResult.Failed("User not found.");
        }

        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            return IdentityOperationResult.Failed(result.Errors.Select(e => e.Description));
        }

        await IdentityAccountHelpers.RevokeSessionsAsync(context, user.Id, revokeSessionsAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return IdentityOperationResult.Success();
    }

    public async Task<UserInfo?> UpdateProfileAsync(string userId, string? fullName, string? phoneNumber, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await UserSessionLock.LockAsync(context, userId, cancellationToken);
        var user = await users.FindByIdAsync(userId);
        if (user is null) return null;

        if (phoneNumber is not null)
        {
            user.PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
            IdentityAccountHelpers.EnsureSecurityWrite(await users.UpdateAsync(user));
        }

        if (fullName is not null)
        {
            var claims = await users.GetClaimsAsync(user);
            var existingClaim = claims.FirstOrDefault(c => c.Type == ClaimTypes.Name);
            var trimmedName = fullName.Trim();
            if (existingClaim is not null)
            {
                if (string.IsNullOrWhiteSpace(trimmedName))
                    IdentityAccountHelpers.EnsureSecurityWrite(await users.RemoveClaimAsync(user, existingClaim));
                else
                    IdentityAccountHelpers.EnsureSecurityWrite(await users.ReplaceClaimAsync(user, existingClaim, new Claim(ClaimTypes.Name, trimmedName)));
            }
            else if (!string.IsNullOrWhiteSpace(trimmedName))
            {
                IdentityAccountHelpers.EnsureSecurityWrite(await users.AddClaimAsync(user, new Claim(ClaimTypes.Name, trimmedName)));
            }
        }

        var result = await IdentityAccountHelpers.ToUserAsync(users, user);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
