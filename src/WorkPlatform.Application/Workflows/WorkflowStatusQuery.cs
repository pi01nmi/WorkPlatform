using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Common;
using WorkPlatform.Domain.Workflows;

namespace WorkPlatform.Application.Workflows;

public sealed record WorkflowRunInfo(string TriggerRef, WorkflowExecutionStatus Status, DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc, int Attempts, string? Summary, string? Error, int NotificationsEnqueued);

public sealed record WorkflowInfo(string Key, string Name, bool Enabled, string Trigger, WorkflowRunInfo? LastRun);

/// <summary>Danh sách workflow và lần chạy gần nhất (cho lệnh /tudong, MCP và dòng lệnh).</summary>
public sealed class WorkflowStatusQuery(IPlatformDbContext db, IEnumerable<IWorkflow> workflows, IOptions<WorkflowOptions> options, LocalClock clock)
{
    public async Task<IReadOnlyList<WorkflowInfo>> GetAsync(CancellationToken ct)
    {
        var list = new List<WorkflowInfo>();
        foreach (var wf in workflows)
        {
            var last = await db.WorkflowExecutions.AsNoTracking().Where(e => e.WorkflowKey == wf.Key)
                .OrderByDescending(e => e.StartedAtUtc).FirstOrDefaultAsync(ct);
            list.Add(new WorkflowInfo(wf.Key, wf.Name, options.Value.Enabled && wf.Enabled,
                wf.Schedule?.Describe() ?? "sau mỗi lần đồng bộ dự án",
                last is null ? null : new WorkflowRunInfo(last.TriggerRef, last.Status, last.StartedAtUtc, last.FinishedAtUtc,
                    last.Attempts, last.Summary, last.Error, last.NotificationsEnqueued)));
        }
        return list;
    }

    public async Task<IReadOnlyList<WorkflowRunInfo>> GetRecentRunsAsync(string? key, int take, CancellationToken ct) =>
        await db.WorkflowExecutions.AsNoTracking()
            .Where(e => key == null || e.WorkflowKey == key)
            .OrderByDescending(e => e.StartedAtUtc).Take(take)
            .Select(e => new WorkflowRunInfo(e.WorkflowKey + " " + e.TriggerRef, e.Status, e.StartedAtUtc, e.FinishedAtUtc,
                e.Attempts, e.Summary, e.Error, e.NotificationsEnqueued))
            .ToListAsync(ct);

    public async Task<string> FormatAsync(CancellationToken ct)
    {
        var items = await GetAsync(ct);
        var sb = new StringBuilder(options.Value.Enabled ? "⚙️ Tự động hóa\n" : "⚙️ Tự động hóa: ĐANG TẮT (Workflows:Enabled)\n");
        foreach (var w in items)
        {
            sb.AppendLine().AppendLine($"{(w.Enabled ? "🟢" : "⚪")} {w.Name} – {w.Trigger}");
            if (w.LastRun is { } r)
                sb.AppendLine($"   Lần gần nhất {clock.ToLocal(r.StartedAtUtc):HH:mm dd/MM}: {StatusText(r.Status)} – {r.Summary ?? r.Error}");
            else
                sb.AppendLine("   Chưa chạy lần nào.");
        }
        sb.AppendLine().Append("Đổi giờ/tắt bật trong appsettings.json, mục Workflows.");
        return sb.ToString();
    }

    private static string StatusText(WorkflowExecutionStatus s) => s switch
    {
        WorkflowExecutionStatus.Succeeded => "đã gửi",
        WorkflowExecutionStatus.Skipped => "bỏ qua",
        WorkflowExecutionStatus.Failed => "lỗi",
        _ => "đang chạy",
    };
}
