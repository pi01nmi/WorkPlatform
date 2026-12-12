using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Workflows;

namespace WorkPlatform.Mcp;

/// <summary>Xem trạng thái nhắc việc tự động (Phase 10). Chỉ xem: không chạy, không bật/tắt workflow.</summary>
[McpServerToolType]
public sealed class AutomationTools(ToolRunner runner, WorkflowStatusQuery status, LocalClock clock)
{
    [McpServerTool(Name = "get_automation_status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Danh sách workflow nhắc việc tự động (nhắc sáng, thay đổi từ CRM, sắp đến hạn, chờ duyệt, báo cáo tuần): " +
                 "bật/tắt, lịch, lần chạy gần nhất và 20 lần chạy gần đây. Dùng khi hỏi 'sáng nay bot đã nhắc chưa', 'vì sao không nhận báo cáo tuần'.")]
    public Task<CallToolResult> GetAutomationStatus(CancellationToken ct = default) =>
        runner.RunAsync("get_automation_status", null, async () =>
        {
            var workflows = await status.GetAsync(ct);
            var recent = await status.GetRecentRunsAsync(null, 20, ct);
            return new
            {
                source = "local",
                workflows = workflows.Select(w => new
                {
                    w.Key, w.Name, w.Enabled, w.Trigger,
                    lastRun = w.LastRun is { } r ? Run(r) : null,
                }),
                recentRuns = recent.Select(Run),
                note = "Đổi lịch/bật tắt trong appsettings.json (mục Workflows) của dịch vụ. Tin gửi qua Zalo theo hàng đợi, giờ yên lặng 21:00–07:00.",
            };
        }, ct);

    private object Run(WorkflowRunInfo r) => new
    {
        trigger = r.TriggerRef, status = r.Status, startedAt = clock.ToLocal(r.StartedAtUtc).ToString("yyyy-MM-dd HH:mm"),
        r.Attempts, r.Summary, r.Error, notifications = r.NotificationsEnqueued,
    };
}
