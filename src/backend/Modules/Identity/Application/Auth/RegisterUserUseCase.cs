using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Application.Auth;

/// <summary>Hợp đồng use case đăng ký tài khoản người dùng mới.</summary>
public interface IRegisterUser
{
    Task<AuthResult> ExecuteAsync(RegisterRequest request, CancellationToken cancellationToken = default);
    Task<AuthResult> ExecuteAsync(RegisterRequest request, CancellationToken cancellationToken, bool requireEmailVerification);
}

/// <summary>
/// Xử lý nghiệp vụ đăng ký người dùng:
/// - Tạo tài khoản với vai trò mặc định là Requester.
/// - Phát sinh access token JWT ngay sau khi đăng ký thành công.
/// </summary>
internal sealed class RegisterUserUseCase(
    IAuthAccountGateway accounts,
    IAccessTokenIssuer tokens,
    IRegistrationPolicy? registrationPolicy = null) : IRegisterUser
{
    public Task<AuthResult> ExecuteAsync(RegisterRequest request, CancellationToken cancellationToken = default) =>
        ExecuteAsync(request, cancellationToken, false);

    public async Task<AuthResult> ExecuteAsync(RegisterRequest request, CancellationToken cancellationToken, bool requireEmailVerification)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (registrationPolicy is not null && !registrationPolicy.IsAllowed(request.Email, out var policyError))
        {
            return AuthResult.Failed([policyError ?? "Không được phép tự đăng ký tài khoản."]);
        }

        var result = await accounts.CreateRequesterAsync(request.Email, request.Password, request.FullName, !requireEmailVerification, cancellationToken);
        if (result.User is null) return AuthResult.Failed(result.Errors);
        var user = result.User;
        return requireEmailVerification
            ? new AuthResult { Succeeded = true, User = user, RequiresEmailVerification = true }
            : AuthResult.Success(tokens.GenerateToken(user), user);
    }
}
