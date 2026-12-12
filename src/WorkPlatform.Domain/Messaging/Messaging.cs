namespace WorkPlatform.Domain.Messaging;

public enum InboundStatus { Received, Processed, Ignored, Failed }

/// <summary>Tin nhắn nhận từ kênh chat (Zalo Bot). EventKey duy nhất để chống xử lý trùng.</summary>
public sealed class InboundMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Channel { get; set; } = "";
    /// <summary>message_id của Zalo (duy nhất theo kênh).</summary>
    public string EventKey { get; set; } = "";
    public string EventName { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string? SenderName { get; set; }
    public string? Text { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
    public DateTimeOffset? ProcessedAtUtc { get; set; }
    public InboundStatus Status { get; set; } = InboundStatus.Received;
    public string? Note { get; set; }
}

/// <summary>
/// Liên kết giữa chủ máy (người dùng duy nhất) và một chat Zalo đã xác minh.
/// Bản một người dùng: tối đa một liên kết còn hiệu lực cho mỗi kênh.
/// </summary>
public sealed class ChannelBinding
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Channel { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string? DisplayName { get; set; }
    public DateTimeOffset VerifiedAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public bool IsActive => RevokedAtUtc is null;
}

/// <summary>Mã liên kết dùng một lần, chỉ lưu hash. Mã hiển thị trên máy tính của chủ máy.</summary>
public sealed class LinkCode
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Channel { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public string? ConsumedByChatId { get; set; }
}
