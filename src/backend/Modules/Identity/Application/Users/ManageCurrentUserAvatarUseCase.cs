using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Identity.Application.Users;

public sealed record AvatarUploadRequest(string FileName, string ContentType, long SizeBytes);
public sealed record AvatarConfirmRequest(string StorageKey, string ContentType, long SizeBytes);
public sealed record AvatarUploadUrlResponse(string UploadUrl, string StorageKey, int ExpirySeconds, IReadOnlyDictionary<string, string> RequiredHeaders);

public interface IManageCurrentUserAvatar
{
    Task<AvatarUploadUrlResponse> CreateUploadUrlAsync(AvatarUploadRequest request, CancellationToken cancellationToken = default);
    Task<UserInfo?> ConfirmAsync(AvatarConfirmRequest request, CancellationToken cancellationToken = default);
    Task<UserInfo?> DeleteAsync(CancellationToken cancellationToken = default);
}

internal sealed class ManageCurrentUserAvatarUseCase(
    IUserProfileGateway profiles,
    ICurrentUser currentUser,
    IObjectStorageService storage) : IManageCurrentUserAvatar
{
    private const long MaxSizeBytes = 2 * 1024 * 1024;

    public async Task<AvatarUploadUrlResponse> CreateUploadUrlAsync(AvatarUploadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var contentType = NormalizeContentType(request.ContentType);
        var extension = Validate(request.FileName, contentType, request.SizeBytes);
        var userId = AuthenticatedActor.RequireId(currentUser).ToString("D");
        var key = $"uploads/pending/avatars/{userId}/{Guid.NewGuid():N}.{extension}";
        var expiresAt = DateTime.UtcNow.AddSeconds(storage.UploadExpirySeconds);
        var upload = await storage.CreateUploadAsync(storage.DefaultBucket, key, contentType, request.SizeBytes, expiresAt, cancellationToken);
        return new AvatarUploadUrlResponse(upload.Url, key, storage.UploadExpirySeconds,
            upload.RequiredHeaders ?? new Dictionary<string, string>());
    }

    public async Task<UserInfo?> ConfirmAsync(AvatarConfirmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var contentType = NormalizeContentType(request.ContentType);
        var extension = Validate("avatar." + ExtensionFor(contentType), contentType, request.SizeBytes);
        var userId = AuthenticatedActor.RequireId(currentUser).ToString("D");
        var pendingPrefix = $"uploads/pending/avatars/{userId}/";
        if (!IsPendingStorageKey(request.StorageKey, pendingPrefix, extension))
            throw new ArgumentException("StorageKey không thuộc avatar đang chờ của người dùng hiện tại.");

        var actual = await storage.StatAsync(storage.DefaultBucket, request.StorageKey, cancellationToken);
        if (actual is null || actual.Size != request.SizeBytes ||
            !string.Equals(NormalizeContentType(actual.ContentType), contentType, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(actual.ETag))
        {
            await DeleteBestEffortAsync(request.StorageKey, cancellationToken);
            throw new ArgumentException("Tệp avatar đã tải lên không khớp với thông tin yêu cầu.");
        }

        var bytes = await storage.ReadPrefixAsync(storage.DefaultBucket, request.StorageKey, actual.ETag, 16, cancellationToken);
        if (bytes.Length > 16 || !HasExpectedSignature(bytes, contentType))
        {
            await DeleteBestEffortAsync(request.StorageKey, cancellationToken);
            throw new ArgumentException("Nội dung tệp avatar không khớp với loại ảnh được khai báo.");
        }

        var finalKey = $"avatars/{userId}/{Guid.NewGuid():N}.{extension}";
        var copied = false;
        try
        {
            await storage.CopyAsync(storage.DefaultBucket, request.StorageKey, finalKey, actual.ETag, cancellationToken);
            copied = true;
            var user = await profiles.SetAvatarAsync(userId, null, finalKey, cancellationToken);
            if (user is null)
            {
                await DeleteBestEffortAsync(finalKey, cancellationToken);
                return null;
            }
            await DeleteBestEffortAsync(request.StorageKey, cancellationToken);
            return user;
        }
        catch
        {
            if (copied) await DeleteBestEffortAsync(finalKey, cancellationToken);
            throw;
        }
    }

    public Task<UserInfo?> DeleteAsync(CancellationToken cancellationToken = default)
    {
        var userId = AuthenticatedActor.RequireId(currentUser).ToString("D");
        return profiles.SetAvatarAsync(userId, null, null, cancellationToken);
    }

    private static string Validate(string fileName, string contentType, long sizeBytes)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 || fileName.Contains('/') || fileName.Contains('\\'))
            throw new ArgumentException("Tên tệp avatar không hợp lệ.");
        if (sizeBytes is < 1 or > MaxSizeBytes)
            throw new ArgumentException("Avatar phải có kích thước từ 1 byte đến 2 MB.");
        return ExtensionFor(contentType);
    }

    private static string NormalizeContentType(string contentType) => contentType?.Trim().ToLowerInvariant() ?? string.Empty;

    private static string ExtensionFor(string contentType) => NormalizeContentType(contentType) switch
    {
        "image/jpeg" => "jpg",
        "image/png" => "png",
        "image/webp" => "webp",
        _ => throw new ArgumentException("Avatar chỉ hỗ trợ image/jpeg, image/png hoặc image/webp.")
    };

    private static bool IsPendingStorageKey(string key, string prefix, string extension)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 300 || !key.StartsWith(prefix, StringComparison.Ordinal) ||
            key.Contains("..", StringComparison.Ordinal) || key.Contains('\\') || key.Any(char.IsControl))
            return false;

        var fileName = key[prefix.Length..];
        if (fileName.Length != 32 + 1 + extension.Length || fileName[32] != '.' ||
            !string.Equals(fileName[33..], extension, StringComparison.Ordinal))
            return false;
        return fileName.AsSpan(0, 32).ToString().All(Uri.IsHexDigit);
    }

    private static bool HasExpectedSignature(byte[] bytes, string contentType) => contentType switch
    {
        "image/jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
        "image/png" => bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        "image/webp" => bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' && bytes[3] == (byte)'F' && bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P',
        _ => false
    };

    private async Task DeleteBestEffortAsync(string key, CancellationToken cancellationToken)
    {
        try { await storage.DeleteAsync(storage.DefaultBucket, key, cancellationToken); }
        catch (Exception) { }
    }
}
