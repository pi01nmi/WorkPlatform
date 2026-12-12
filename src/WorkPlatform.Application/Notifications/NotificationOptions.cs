using System.ComponentModel.DataAnnotations;

namespace WorkPlatform.Application.Notifications;

public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>Bật thì KHÔNG gửi thật, chỉ ghi log + lịch sử (trạng thái DryRun).</summary>
    public bool DryRun { get; set; }

    /// <summary>Giờ yên lặng (giờ địa phương), tin Low/Normal dời tới khi hết giờ yên lặng. Tin High (trả lời) không bị dời.</summary>
    public TimeOnly QuietHoursStart { get; set; } = new(21, 0);
    public TimeOnly QuietHoursEnd { get; set; } = new(7, 0);

    public string TimeZoneId { get; set; } = "Asia/Ho_Chi_Minh";

    [Range(1, 10)] public int MaxAttempts { get; set; } = 5;
    [Range(1, 10)] public int MaxAttemptsHighPriority { get; set; } = 3;

    /// <summary>Giới hạn độ dài một tin Zalo Bot (2000 ký tự).</summary>
    [Range(100, 2000)] public int MaxMessageLength { get; set; } = 2000;

    [Range(1, 300)] public int DispatchIntervalSeconds { get; set; } = 5;
}
