using System.Text.Json;
using System.Text.Json.Nodes;
using WorkPlatform.FakeZalo;

// Zalo Bot Platform GIẢ LẬP để chạy thử khi không muốn gửi tin thật.
// API: POST /bot{token}/getMe | getUpdates | sendMessage (giống bot-api.zaloplatforms.com).
// Giao diện chat thử: http://localhost:5090/
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<FakeZaloState>();
var app = builder.Build();
var token = app.Configuration["FakeZalo:BotToken"] ?? "123456:fake-token"; // token GIẢ, không phải secret

static IResult Error(int code, string description, int http = 200) =>
    Results.Json(new { ok = false, error_code = code, description }, statusCode: http);

app.MapPost("/bot{botToken}/{method}", async (string botToken, string method, HttpRequest req, FakeZaloState state, CancellationToken ct) =>
{
    if (botToken != token) return Error(401, "Unauthorized", 401);
    var body = await JsonSerializer.DeserializeAsync<JsonObject>(req.Body, cancellationToken: ct) ?? [];
    switch (method)
    {
        case "getMe":
            return Results.Json(new { ok = true, result = new { id = "123456", account_name = "WorkPlatform Bot (giả lập)", account_type = "BASIC", can_join_groups = false } });
        case "getUpdates":
            var timeout = int.TryParse(body["timeout"]?.ToString(), out var t) ? Math.Clamp(t, 1, 60) : 30;
            var update = await state.WaitForUpdateAsync(TimeSpan.FromSeconds(timeout), ct);
            return update is null ? Error(408, "Request timeout") : Results.Json(new JsonObject { ["ok"] = true, ["result"] = update });
        case "sendMessage":
            var chatId = body["chat_id"]?.ToString();
            var text = body["text"]?.ToString() ?? "";
            if (string.IsNullOrEmpty(chatId)) return Error(400, "chat_id is required", 400);
            if (text.Length is < 1 or > 2000) return Error(400, "text length must be 1-2000", 400);
            if (state.FailNextSends > 0)
            {
                state.FailNextSends--;
                return Error(state.FailSendCode, "Simulated failure", state.FailSendCode);
            }
            var id = state.BotSends(chatId, text);
            return Results.Json(new { ok = true, result = new { message_id = id, date = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } });
        default:
            return Error(404, "Method not found", 404);
    }
});

// ---- Giao diện thử nghiệm ----
app.MapPost("/_ui/send", async (HttpRequest req, FakeZaloState state) =>
{
    var body = await JsonSerializer.DeserializeAsync<JsonObject>(req.Body) ?? [];
    var text = body["text"]?.ToString();
    if (string.IsNullOrWhiteSpace(text)) return Results.BadRequest();
    var asStranger = body["stranger"]?.GetValue<bool>() == true;
    state.UserSends(text, asStranger ? FakeZaloState.StrangerChatId : FakeZaloState.OwnerChatId,
        asStranger ? "Người lạ" : "Tuấn Anh (thử)");
    return Results.Ok();
});
app.MapGet("/_ui/messages", (FakeZaloState state) => Results.Json(state.Log));
app.MapGet("/", () => Results.Content(ChatPage.Html, "text/html; charset=utf-8"));

app.Run();

