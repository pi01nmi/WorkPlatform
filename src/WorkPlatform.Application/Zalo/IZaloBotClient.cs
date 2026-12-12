namespace WorkPlatform.Application.Zalo;

public sealed record ZaloBotInfo(string Id, string? AccountName);

public sealed record ZaloIncomingMessage(
    string EventName, string MessageId, string ChatId, string? ChatType, string? SenderName, string? Text, DateTimeOffset? Date);

public sealed record ZaloSendResult(string? MessageId);

/// <summary>Zalo Bot Platform HTTP API (https://bot-api.zaloplatforms.com/bot{token}/{method}).</summary>
public interface IZaloBotClient
{
    Task<ZaloBotInfo> GetMeAsync(CancellationToken ct);

    /// <summary>Long polling: trả một sự kiện, hoặc null khi hết thời gian chờ mà không có tin (error_code 408).</summary>
    Task<ZaloIncomingMessage?> GetUpdateAsync(int timeoutSeconds, CancellationToken ct);

    Task<ZaloSendResult> SendMessageAsync(string chatId, string text, CancellationToken ct);
}

/// <summary>Lỗi Zalo Bot API. Thông điệp không bao giờ chứa token.</summary>
public sealed class ZaloApiException(int? errorCode, string message, bool isTransient, Exception? inner = null)
    : Exception(message, inner)
{
    public int? ErrorCode { get; } = errorCode;
    /// <summary>Lỗi tạm thời (mạng, timeout, 429, 5xx) – có thể thử lại.</summary>
    public bool IsTransient { get; } = isTransient;
}
