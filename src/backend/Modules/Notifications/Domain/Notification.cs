namespace ServiceDesk.Modules.Notifications.Domain;

/// <summary>
/// Thực thể thông báo trong ứng dụng (in-app) thuộc quyền sở hữu của một người nhận cụ thể.
/// </summary>
public sealed class Notification
{
    public const int MaxEventTypeLength = 64;
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 1000;
    public const int MaxEntityTypeLength = 32;
    public const int MaxDeduplicationKeyLength = 160;

    private Notification()
    {
    }

    public Guid Id { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public string? EntityType { get; private set; }
    public Guid? EntityId { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime? ReadAt { get; private set; }
    public string? DeduplicationKey { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public static Notification Create(
        Guid recipientUserId,
        string eventType,
        string title,
        string body,
        DateTime createdAt,
        string? entityType = null,
        Guid? entityId = null,
        string? deduplicationKey = null)
    {
        if (recipientUserId == Guid.Empty)
            throw new ArgumentException("Mã người nhận thông báo là bắt buộc.", nameof(recipientUserId));

        var normalizedEventType = RequireText(eventType, MaxEventTypeLength, nameof(eventType), "Loại sự kiện thông báo");
        var normalizedTitle = RequireText(title, MaxTitleLength, nameof(title), "Tiêu đề thông báo");
        var normalizedBody = RequireText(body, MaxBodyLength, nameof(body), "Nội dung thông báo");
        var normalizedEntityType = NormalizeOptional(entityType, MaxEntityTypeLength, nameof(entityType), "Loại thực thể");
        var normalizedDedupKey = NormalizeOptional(deduplicationKey, MaxDeduplicationKeyLength, nameof(deduplicationKey), "Khóa chống trùng");

        return new Notification
        {
            Id = Guid.NewGuid(),
            RecipientUserId = recipientUserId,
            EventType = normalizedEventType,
            Title = normalizedTitle,
            Body = normalizedBody,
            EntityType = normalizedEntityType,
            EntityId = entityId,
            IsRead = false,
            ReadAt = null,
            DeduplicationKey = normalizedDedupKey,
            CreatedAt = createdAt
        };
    }

    /// <summary>Đánh dấu đã đọc (idempotent): giữ nguyên <see cref="ReadAt"/> nếu đã đọc trước đó.</summary>
    public bool MarkRead(DateTime now)
    {
        if (IsRead) return false;
        IsRead = true;
        ReadAt = now;
        return true;
    }

    private static string RequireText(string value, int maxLength, string paramName, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label} là bắt buộc.", paramName);
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{label} vượt quá giới hạn {maxLength} ký tự.", paramName);
        return trimmed;
    }

    private static string? NormalizeOptional(string? value, int maxLength, string paramName, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{label} vượt quá giới hạn {maxLength} ký tự.", paramName);
        return trimmed;
    }
}
