using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Owner;
using WorkPlatform.Domain.Audit;

namespace WorkPlatform.Mcp;

/// <summary>Lỗi nghiệp vụ có thể báo thẳng cho Claude (đầu vào sai, chưa có dữ liệu…).</summary>
public sealed class ToolUserException(string message) : Exception(message);

/// <summary>
/// Khung chung cho mọi tool MCP: chuẩn hóa JSON, bắt lỗi thành thông báo dễ hiểu (không lộ secret/stack trace)
/// và ghi audit log (tên tool, tham số, kết quả, thời gian). Audit lỗi thì chỉ ghi stderr, không làm hỏng câu trả lời.
/// </summary>
public sealed class ToolRunner(IServiceScopeFactory scopes, ILogger<ToolRunner> logger)
{
    public const int MaxItems = 50;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // giữ nguyên tiếng Việt
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<CallToolResult> RunAsync(string tool, object? args, Func<Task<object>> body, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string outcome;
        CallToolResult result;
        try
        {
            var payload = await body();
            result = Text(payload as string ?? JsonSerializer.Serialize(payload, Json));
            outcome = "Success";
        }
        catch (ToolUserException ex)
        {
            result = Error(ex.Message);
            outcome = "Rejected";
        }
        catch (CrmApiException ex)
        {
            result = Error($"Không đọc được dữ liệu từ CRM ({ex.ErrorCode}): {ex.Message}");
            outcome = "CrmError";
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            logger.LogWarning("SQLite lỗi trong tool {Tool}: {Code}", tool, ex.SqliteErrorCode);
            result = Error("Chưa đọc được dữ liệu cục bộ: dịch vụ WorkPlatform chưa chạy lần nào trên máy này, " +
                           "hoặc file cơ sở dữ liệu đang bị khóa/không có quyền đọc.");
            outcome = "DbError";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tool {Tool} lỗi", tool);
            result = Error($"Lỗi nội bộ khi chạy {tool} ({ex.GetType().Name}). Xem log của MCP server.");
            outcome = "Failed";
        }

        await AuditAsync(tool, args, outcome, sw.ElapsedMilliseconds);
        return result;
    }

    /// <summary>Lấy chủ máy (Owner:CrmUserName). Báo lỗi rõ ràng nếu chưa cấu hình hoặc chưa đồng bộ.</summary>
    public static async Task<OwnerInfo> RequireOwnerAsync(OwnerResolver resolver, CancellationToken ct) =>
        await resolver.GetAsync(ct) ?? throw new ToolUserException(
            "Chưa xác định được người dùng: cấu hình Owner:CrmUserName chưa đặt, hoặc dữ liệu người dùng CRM chưa được đồng bộ.");

    private async Task AuditAsync(string tool, object? args, string outcome, long elapsedMs)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IPlatformDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                OccurredAtUtc = DateTimeOffset.UtcNow,
                ActorType = "User",
                ActorId = "claude-desktop",
                Action = "mcp.tool",
                TargetType = "McpTool",
                TargetId = tool,
                Outcome = outcome,
                DetailsJson = JsonSerializer.Serialize(new { args, elapsedMs }, Json),
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Không ghi được audit cho tool {Tool}: {Error}", tool, ex.GetType().Name);
        }
    }

    private static CallToolResult Text(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    private static CallToolResult Error(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
