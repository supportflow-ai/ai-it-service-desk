namespace ServiceDesk.SharedKernel.Application.Abstractions;

/// <summary>
/// Yêu cầu phát hành một thông báo trong ứng dụng (in-app) và tùy chọn xếp hàng gửi email bất đồng bộ.
/// </summary>
public sealed record NotificationDispatch(
    string EventType,
    Guid RecipientUserId,
    string Title,
    string Body,
    string? EntityType = null,
    Guid? EntityId = null,
    string? EmailSubject = null,
    string? EmailBody = null,
    string? DeduplicationKey = null);

/// <summary>
/// Cổng phát hành thông báo xuyên module do module Notifications cài đặt.
/// Các module nghiệp vụ chỉ phụ thuộc cổng này trong SharedKernel để tránh vòng phụ thuộc.
/// </summary>
public interface INotificationPublisher
{
    /// <summary>
    /// Ghi thông báo vào kho bền vững và xếp hàng email outbox (nếu có <see cref="NotificationDispatch.EmailSubject"/>).
    /// Tuyệt đối không gửi SMTP đồng bộ trong luồng yêu cầu HTTP.
    /// </summary>
    Task EnqueueAsync(IReadOnlyCollection<NotificationDispatch> items, CancellationToken cancellationToken = default);
}

/// <summary>
/// Bản cài đặt rỗng dùng làm mặc định an toàn cho unit test hoặc cấu hình DI tối thiểu.
/// </summary>
public sealed class NoOpNotificationPublisher : INotificationPublisher
{
    public static readonly NoOpNotificationPublisher Instance = new();

    public Task EnqueueAsync(IReadOnlyCollection<NotificationDispatch> items, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
