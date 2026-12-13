namespace ServiceDesk.SharedKernel.Application;

/// <summary>
/// Ngoại lệ ném ra khi một dịch vụ phụ thuộc bên ngoài (Cloudflare R2, AI Provider...) không khả dụng.
/// Tầng Endpoint map ngoại lệ này sang HTTP 503 Service Unavailable.
/// </summary>
public class ServiceUnavailableException(string message) : Exception(message);
