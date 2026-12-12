using System.ComponentModel.DataAnnotations;

namespace WorkPlatform.Infrastructure.Zalo;

/// <summary>
/// Cấu hình Zalo Bot Platform. <see cref="BotToken"/> là SECRET (dạng "botId:secret"), chỉ đặt qua User Secrets
/// hoặc biến môi trường WorkPlatform__Zalo__BotToken. Token nằm trong URL nên KHÔNG BAO GIỜ log URL.
/// </summary>
public sealed class ZaloOptions
{
    public const string Section = "Zalo";

    public bool Enabled { get; set; } = true;
    [Required, Url] public string BaseUrl { get; set; } = "https://bot-api.zaloplatforms.com/";
    public string? BotToken { get; set; }
    [Range(5, 60)] public int PollTimeoutSeconds { get; set; } = 30;
    [Range(5, 120)] public int SendTimeoutSeconds { get; set; } = 15;

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(BotToken);
}
