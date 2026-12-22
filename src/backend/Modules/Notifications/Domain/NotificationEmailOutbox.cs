namespace ServiceDesk.Modules.Notifications.Domain;

/// <summary>
/// Hàng đợi bền vững gửi email thông báo bất đồng bộ (outbox).
/// Chỉ lưu <see cref="RecipientUserId"/> (không chép plaintext email vào bảng queue để hạn chế PII).
/// </summary>
public sealed class NotificationEmailOutbox
{
    public const int MaxAttempts = 5;
    public const int MaxSubjectLength = 200;
    public const int MaxBodyLength = 8000;
    public const int MaxFailureCodeLength = 64;
    public const int LeaseSeconds = 60;
    public const int RetentionDays = 30;

    private NotificationEmailOutbox()
    {
    }

    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public string Subject { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public int Attempts { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTime? LeaseUntil { get; private set; }
    public DateTime? SentAt { get; private set; }
    public DateTime? FailedPermanentlyAt { get; private set; }
    public string? FailureCode { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public static NotificationEmailOutbox Create(
        Guid notificationId,
        Guid recipientUserId,
        string subject,
        string body,
        DateTime now)
    {
        if (notificationId == Guid.Empty)
            throw new ArgumentException("Mã thông báo là bắt buộc.", nameof(notificationId));
        if (recipientUserId == Guid.Empty)
            throw new ArgumentException("Mã người nhận là bắt buộc.", nameof(recipientUserId));
        if (string.IsNullOrWhiteSpace(subject))
            throw new ArgumentException("Tiêu đề email là bắt buộc.", nameof(subject));
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Nội dung email là bắt buộc.", nameof(body));

        var trimmedSubject = subject.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (trimmedSubject.Length > MaxSubjectLength)
            throw new ArgumentException($"Tiêu đề email vượt quá giới hạn {MaxSubjectLength} ký tự.", nameof(subject));

        var trimmedBody = body.Trim();
        if (trimmedBody.Length > MaxBodyLength)
            throw new ArgumentException($"Nội dung email vượt quá giới hạn {MaxBodyLength} ký tự.", nameof(body));

        return new NotificationEmailOutbox
        {
            Id = Guid.NewGuid(),
            NotificationId = notificationId,
            RecipientUserId = recipientUserId,
            Subject = trimmedSubject,
            Body = trimmedBody,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now
        };
    }

    /// <summary>Tính thời gian backoff lũy tiến (5s, 10s, 20s, 40s, tối đa 60s).</summary>
    public static TimeSpan ComputeBackoff(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 4);
        var seconds = Math.Min(60, 5 * (1 << exponent));
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Xác định bản ghi có phải dừng vĩnh viễn hay tiếp tục thử lại.</summary>
    public static bool ShouldFailPermanently(int attempts, bool isPermanentError) =>
        isPermanentError || attempts >= MaxAttempts;

    public void MarkClaimed(Guid leaseId, DateTime now)
    {
        if (leaseId == Guid.Empty) throw new ArgumentException("Lease ID là bắt buộc.", nameof(leaseId));
        LeaseId = leaseId;
        LeaseUntil = now.AddSeconds(LeaseSeconds);
        Attempts++;
    }

    public void MarkSent(DateTime now)
    {
        SentAt = now;
        LeaseId = null;
        LeaseUntil = null;
        FailureCode = null;
    }

    public void RecordFailure(DateTime now, bool isPermanentError, string failureCode)
    {
        var normalizedCode = NormalizeFailureCode(failureCode);
        FailureCode = normalizedCode;
        LeaseId = null;
        LeaseUntil = null;

        if (ShouldFailPermanently(Attempts, isPermanentError))
        {
            FailedPermanentlyAt = now;
        }
        else
        {
            NextAttemptAt = now.Add(ComputeBackoff(Attempts));
        }
    }

    private static string NormalizeFailureCode(string failureCode)
    {
        if (string.IsNullOrWhiteSpace(failureCode)) return "UnknownFailure";
        var trimmed = failureCode.Trim();
        return trimmed.Length <= MaxFailureCodeLength ? trimmed : trimmed[..MaxFailureCodeLength];
    }
}
