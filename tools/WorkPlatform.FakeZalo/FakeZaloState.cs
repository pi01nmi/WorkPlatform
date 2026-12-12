using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace WorkPlatform.FakeZalo;

public sealed record ChatLine(string From, string Text, DateTimeOffset At);

/// <summary>Trạng thái in-memory của Zalo Bot GIẢ LẬP.</summary>
public sealed class FakeZaloState
{
    public const string OwnerChatId = "chat-owner-0001";
    public const string StrangerChatId = "chat-stranger-0002";

    private readonly Channel<JsonObject> _updates = Channel.CreateUnbounded<JsonObject>();
    private readonly List<ChatLine> _log = [];
    private readonly Lock _gate = new();
    private int _messageSeq;
    public int FailNextSends { get; set; }
    public int FailSendCode { get; set; } = 500;

    public IReadOnlyList<ChatLine> Log { get { lock (_gate) return _log.ToList(); } }
    public IReadOnlyList<(string ChatId, string Text)> Sent { get { lock (_gate) return _sent.ToList(); } }
    private readonly List<(string, string)> _sent = [];

    /// <summary>Mô phỏng người dùng nhắn bot. Trả message_id.</summary>
    public string UserSends(string text, string chatId = OwnerChatId, string name = "Người dùng thử", string? messageId = null)
    {
        messageId ??= $"m{Interlocked.Increment(ref _messageSeq):D6}";
        var update = new JsonObject
        {
            ["event_name"] = "message.text.received",
            ["message"] = new JsonObject
            {
                ["from"] = new JsonObject { ["id"] = chatId, ["display_name"] = name, ["is_bot"] = false },
                ["chat"] = new JsonObject { ["id"] = chatId, ["chat_type"] = "PRIVATE" },
                ["text"] = text,
                ["message_id"] = messageId,
                ["date"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            },
        };
        lock (_gate) _log.Add(new ChatLine(chatId == OwnerChatId ? "user" : "stranger", text, DateTimeOffset.UtcNow));
        _updates.Writer.TryWrite(update);
        return messageId;
    }

    public async Task<JsonObject?> WaitForUpdateAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { return await _updates.Reader.ReadAsync(cts.Token); }
        catch (OperationCanceledException) { return null; }
    }

    public string BotSends(string chatId, string text)
    {
        lock (_gate)
        {
            _sent.Add((chatId, text));
            _log.Add(new ChatLine(chatId == OwnerChatId ? "bot" : "bot→stranger", text, DateTimeOffset.UtcNow));
        }
        return $"b{Interlocked.Increment(ref _messageSeq):D6}";
    }
}
