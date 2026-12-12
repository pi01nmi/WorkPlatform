using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkPlatform.Application.Sync;

namespace WorkPlatform.Mcp;

/// <summary>
/// Tool MCP kiểm tra trạng thái dữ liệu. Tool nghiệp vụ nằm ở <see cref="WorkTools"/> và <see cref="MealTools"/>.
/// </summary>
[McpServerToolType]
public sealed class StatusTools(SyncStatusQuery statusQuery, ToolRunner runner)
{
    [McpServerTool(Name = "get_sync_status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Cho biết dữ liệu CRM trong bộ nhớ đệm cục bộ được đồng bộ lần cuối khi nào, kết quả ra sao, " +
                 "và số lượng người dùng/dự án/việc đang có. Dùng trước khi trả lời để biết dữ liệu mới đến đâu.")]
    public Task<CallToolResult> GetSyncStatus(CancellationToken ct = default) =>
        runner.RunAsync("get_sync_status", null, async () => await statusQuery.GetAsync(ct), ct);
}
