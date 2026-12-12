using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Zalo;

namespace WorkPlatform.Infrastructure.Zalo;

/// <summary>
/// Client Zalo Bot Platform: POST {BaseUrl}bot{token}/{method}, JSON. Response: { ok, result | error_code, description }.
/// getUpdates trả MỘT sự kiện mỗi lần gọi; hết thời gian chờ mà không có tin ⇒ error_code 408.
/// Nguồn: docs.zaloplatforms.com (Bot API) + triển khai cộng đồng – xem CRM_Analysis/12.
/// </summary>
public sealed class ZaloBotClient(HttpClient http, IOptionsMonitor<ZaloOptions> options) : IZaloBotClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public async Task<ZaloBotInfo> GetMeAsync(CancellationToken ct)
    {
        var r = await CallAsync("getMe", new { }, TimeSpan.FromSeconds(options.CurrentValue.SendTimeoutSeconds), ct);
        var id = Str(r, "id") ?? throw new ZaloApiException(null, "getMe không trả id bot.", false);
        return new ZaloBotInfo(id, Str(r, "account_name") ?? Str(r, "display_name"));
    }

    public async Task<ZaloIncomingMessage?> GetUpdateAsync(int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            var r = await CallAsync("getUpdates", new { timeout = timeoutSeconds.ToString() }, TimeSpan.FromSeconds(timeoutSeconds + 10), ct);
            // Phòng trường hợp API trả mảng.
            if (r.ValueKind == JsonValueKind.Array) r = r.EnumerateArray().FirstOrDefault();
            return r.ValueKind == JsonValueKind.Object ? ParseUpdate(r) : null;
        }
        catch (ZaloApiException ex) when (ex.ErrorCode == 408)
        {
            return null; // không có tin mới trong thời gian chờ
        }
    }

    public async Task<ZaloSendResult> SendMessageAsync(string chatId, string text, CancellationToken ct)
    {
        var r = await CallAsync("sendMessage", new { chat_id = chatId, text }, TimeSpan.FromSeconds(options.CurrentValue.SendTimeoutSeconds), ct);
        return new ZaloSendResult(Str(r, "message_id"));
    }

    internal static ZaloIncomingMessage? ParseUpdate(JsonElement update)
    {
        var eventName = Str(update, "event_name") ?? "";
        if (!update.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) return null;
        var chatId = msg.TryGetProperty("chat", out var chat) ? Str(chat, "id") : null;
        var messageId = Str(msg, "message_id");
        if (chatId is null || messageId is null) return null;
        string? sender = null;
        if (msg.TryGetProperty("from", out var from)) sender = Str(from, "display_name") ?? Str(from, "name");
        DateTimeOffset? date = msg.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt64(out var ms)
            ? (ms > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.FromUnixTimeSeconds(ms))
            : null;
        return new ZaloIncomingMessage(eventName, messageId, chatId, chat.ValueKind == JsonValueKind.Object ? Str(chat, "chat_type") : null,
            sender, Str(msg, "text"), date);
    }

    private async Task<JsonElement> CallAsync(string method, object body, TimeSpan timeout, CancellationToken ct)
    {
        var token = options.CurrentValue.BotToken;
        if (string.IsNullOrWhiteSpace(token))
            throw new ZaloApiException(null, "Chưa cấu hình Zalo:BotToken.", false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        HttpResponseMessage response;
        try
        {
            // Tiền tố "./" bắt buộc: "bot123:abc/..." sẽ bị hiểu nhầm là URI tuyệt đối có scheme "bot123".
            response = await http.PostAsJsonAsync($"./bot{token}/{method}", body, Json, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ZaloApiException(408, $"Zalo {method}: hết thời gian chờ.", true);
        }
        catch (HttpRequestException ex)
        {
            // Không đưa ex.Message gốc ra ngoài phòng trường hợp có URL chứa token.
            throw new ZaloApiException(null, $"Zalo {method}: lỗi mạng ({ex.HttpRequestError}).", true);
        }

        using (response)
        {
            JsonElement root;
            try
            {
                root = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            }
            catch (JsonException)
            {
                var transient = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ZaloApiException((int)response.StatusCode, $"Zalo {method}: HTTP {(int)response.StatusCode}, nội dung không phải JSON.", transient);
            }

            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            if (ok && response.IsSuccessStatusCode)
                return root.TryGetProperty("result", out var result) ? result.Clone() : default;

            int? code = root.TryGetProperty("error_code", out var ce) && ce.TryGetInt32(out var c) ? c : (int)response.StatusCode;
            var description = Str(root, "description") ?? "không rõ";
            var isTransient = code is 408 or 429 || code >= 500;
            throw new ZaloApiException(code, $"Zalo {method}: lỗi {code} – {Sanitize(description, token)}", isTransient);
        }
    }

    private static string Sanitize(string s, string token) => s.Replace(token, "***", StringComparison.Ordinal);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;
}
