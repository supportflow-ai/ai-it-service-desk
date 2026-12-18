namespace ServiceDesk.SharedKernel.Application;

/// <summary>
/// Ngoại lệ ném ra khi một dịch vụ phụ thuộc bên ngoài (Cloudflare R2, AI Provider...) không khả dụng.
/// Tầng Endpoint map ngoại lệ này sang HTTP 503 Service Unavailable.
/// </summary>
public class ServiceUnavailableException(string message) : Exception(message)
{
    public string? Code { get; init; }

    public static ServiceUnavailableException UploadExpired() =>
        new("Liên kết tải lên đã hết hạn. Vui lòng yêu cầu lại.") { Code = "upload_expired" };
}
