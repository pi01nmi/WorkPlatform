namespace WorkPlatform.Domain.Notifications;

public enum NotificationStatus { Pending, Scheduled, Sending, RetryWaiting, Sent, DryRun, Suppressed, Failed }

public enum NotificationPriority { Low, Normal, High }

/// <summary>Bản ghi outbox: mọi tin gửi đi đều đi qua đây (kể cả trả lời lệnh) để có retry, chống trùng và lịch sử.</summary>
public sealed class Notification
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Khóa chống trùng do nghiệp vụ tạo, gắn với "sự việc" (vd "reply:{messageId}#1").</summary>
    public string IdempotencyKey { get; set; } = "";
    public string Category { get; set; } = "";
    public NotificationPriority Priority { get; set; } = NotificationPriority.Normal;
    public string Channel { get; set; } = "";
    /// <summary>Người nhận cụ thể (trả lời đúng chat đã hỏi). Null = chủ máy theo liên kết hiện hành.</summary>
    public string? ChatId { get; set; }
    public string Text { get; set; } = "";
    public NotificationStatus Status { get; set; } = NotificationStatus.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? NotBeforeUtc { get; set; }
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? LastError { get; set; }
    public string? CorrelationId { get; set; }
    public List<NotificationAttempt> Attempts { get; set; } = [];
}

public sealed class NotificationAttempt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid NotificationId { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset FinishedAtUtc { get; set; }
    /// <summary>Sent | DryRun | Transient | Permanent</summary>
    public string Result { get; set; } = "";
    public string? ErrorCode { get; set; }
    public string? ErrorDetail { get; set; }
}
