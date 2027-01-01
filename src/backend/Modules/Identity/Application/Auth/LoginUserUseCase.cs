using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;

namespace ServiceDesk.Modules.Identity.Application.Auth;

/// <summary>Hợp đồng use case đăng nhập hệ thống.</summary>
public interface ILoginUser
{
    Task<AuthResult> ExecuteAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<AuthResult> ExecuteAsync(LoginRequest request, CancellationToken cancellationToken,
        bool requireEmailVerification, bool isBrowserSession, string? ipAddress, string? userAgent);
}

/// <summary>
/// Xử lý nghiệp vụ đăng nhập:
/// - Xác thực email và mật khẩu (có cơ chế row-lock bảo vệ lockout nhất quán).
/// - Trả về token JWT, refresh token và thông tin user nếu xác thực thành công.
/// </summary>
internal sealed class LoginUserUseCase(
    IAuthAccountGateway accounts,
    IAccessTokenIssuer tokens,
    IClock clock) : ILoginUser
{
    public Task<AuthResult> ExecuteAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
        ExecuteAsync(request, cancellationToken, false, false, null, null);

    public async Task<AuthResult> ExecuteAsync(LoginRequest request, CancellationToken cancellationToken,
        bool requireEmailVerification, bool isBrowserSession, string? ipAddress, string? userAgent)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Kiểm mật khẩu và lưu refresh token trong cùng một giao dịch (xem IAuthAccountGateway.SignInAsync).
        var signIn = await accounts.SignInAsync(request.Email, request.Password, clock.UtcNow.UtcDateTime,
            requireEmailVerification, isBrowserSession, ipAddress, userAgent, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (signIn is null)
        {
            return AuthResult.Failed("Invalid email or password.");
        }

        if (signIn.RequiresEmailVerification)
            return new AuthResult { Errors = ["EmailNotVerified"], RequiresEmailVerification = true };
        if (signIn.MfaChallengeToken is not null)
            return AuthResult.MfaChallenge(signIn.MfaChallengeToken);

        var accessToken = signIn.SessionFamilyId is { } sid
            ? tokens.GenerateToken(signIn.User, sid)
            : tokens.GenerateToken(signIn.User);
        return AuthResult.Success(accessToken, signIn.User, signIn.RawRefreshToken);
    }
}
