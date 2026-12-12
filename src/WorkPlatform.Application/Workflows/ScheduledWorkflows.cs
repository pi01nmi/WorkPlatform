using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Reports;
using WorkPlatform.Application.Tasks;
using WorkPlatform.Domain.Notifications;

namespace WorkPlatform.Application.Workflows;

internal static class WorkflowText
{
    public static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    public const int MaxLines = 15;

    public static void AppendTasks(StringBuilder sb, IReadOnlyList<TaskItem> items)
    {
        foreach (var t in items.Take(MaxLines))
        {
            var due = t.PlannedEnd?.ToString("dd/MM", Vi) ?? "?";
            var late = t.DaysLate > 0 ? $" – trễ {t.DaysLate} ngày" : "";
            sb.AppendLine($"• [{t.ProjectCode}] {t.WbsCode} {t.Name} – hạn {due}{late} – {t.ProgressPercent:0}%");
        }
        if (items.Count > MaxLines) sb.AppendLine($"…và {items.Count - MaxLines} việc khác.");
    }

    public static string Waiting(TimeSpan span) =>
        span.TotalDays >= 1 ? $"{(int)span.TotalDays} ngày" : $"{Math.Max(1, (int)span.TotalHours)} giờ";
}

/// <summary>W1 – Nhắc việc buổi sáng: việc trong kỳ hôm nay và việc quá hạn. Không có gì thì không gửi.</summary>
public sealed class MorningDigestWorkflow(TaskQueries tasks, INotificationService notifications, IOptions<WorkflowOptions> options) : IWorkflow
{
    public string Key => "morning-digest";
    public string Name => "Nhắc việc buổi sáng";
    public WorkflowTriggerKind TriggerKind => WorkflowTriggerKind.Schedule;
    public ScheduleOptions Schedule => options.Value.MorningDigest;
    public bool Enabled => Schedule.Enabled;
    public bool RequiresFreshCache => true;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowContext ctx, CancellationToken ct)
    {
        var today = await tasks.GetForUserAsync(ctx.Owner.CrmUserId, TaskRange.Today, ctx.Today, 0, ct);
        var overdue = await tasks.GetForUserAsync(ctx.Owner.CrmUserId, TaskRange.Overdue, ctx.Today, 0, ct);
        if (today.Items.Count == 0 && overdue.Items.Count == 0) return WorkflowResult.Skipped("Không có việc hôm nay và không có việc quá hạn.");
        if (!ctx.CanNotify) return WorkflowResult.Skipped("Chưa liên kết Zalo.");

        var sb = new StringBuilder($"☀️ Chào buổi sáng! Việc của bạn ngày {ctx.Today.ToString("dd/MM", WorkflowText.Vi)}\n\n");
        sb.AppendLine($"📋 Đang trong kỳ hôm nay: {today.Items.Count}");
        WorkflowText.AppendTasks(sb, today.Items);
        sb.AppendLine();
        sb.AppendLine($"⏰ Quá hạn: {overdue.Items.Count}");
        WorkflowText.AppendTasks(sb, overdue.Items);
        sb.Append("Gõ /sapden để xem việc sắp đến hạn.");

        await notifications.EnqueueAsync(new NotificationRequest(ctx.PeriodKey($"{ctx.Today:yyyy-MM-dd}"), ctx.Category, sb.ToString()), ct);
        return WorkflowResult.Sent($"{today.Items.Count} việc hôm nay, {overdue.Items.Count} quá hạn.");
    }
}

/// <summary>W3 – Cảnh báo sắp đến hạn: việc có hạn trong N ngày tới (không tính hôm nay).</summary>
public sealed class DueSoonWorkflow(TaskQueries tasks, INotificationService notifications, IOptions<WorkflowOptions> options) : IWorkflow
{
    public string Key => "due-soon";
    public string Name => "Cảnh báo sắp đến hạn";
    public WorkflowTriggerKind TriggerKind => WorkflowTriggerKind.Schedule;
    public ScheduleOptions Schedule => options.Value.DueSoon;
    public bool Enabled => Schedule.Enabled;
    public bool RequiresFreshCache => true;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowContext ctx, CancellationToken ct)
    {
        var days = options.Value.DueSoon.DaysAhead;
        var r = await tasks.GetForUserAsync(ctx.Owner.CrmUserId, TaskRange.Upcoming, ctx.Today, days, ct);
        if (r.Items.Count == 0) return WorkflowResult.Skipped($"Không có việc đến hạn trong {days} ngày tới.");
        if (!ctx.CanNotify) return WorkflowResult.Skipped("Chưa liên kết Zalo.");

        var sb = new StringBuilder($"📅 Sắp đến hạn trong {days} ngày tới: {r.Items.Count}\n");
        WorkflowText.AppendTasks(sb, r.Items);
        await notifications.EnqueueAsync(new NotificationRequest(ctx.PeriodKey($"{ctx.Today:yyyy-MM-dd}"), ctx.Category, sb.ToString().TrimEnd()), ct);
        return WorkflowResult.Sent($"{r.Items.Count} việc đến hạn trong {days} ngày.");
    }
}

/// <summary>W4 – Nhắc yêu cầu chờ duyệt lâu. Chỉ gửi tiêu đề, không gửi nội dung chi tiết. Không duyệt thay.</summary>
public sealed class ApprovalReminderWorkflow(
    ApprovalQueries approvals, INotificationService notifications, LocalClock clock, IOptions<WorkflowOptions> options) : IWorkflow
{
    public string Key => "approval-reminder";
    public string Name => "Nhắc yêu cầu chờ duyệt";
    public WorkflowTriggerKind TriggerKind => WorkflowTriggerKind.Schedule;
    public ScheduleOptions Schedule => options.Value.ApprovalReminder;
    public bool Enabled => Schedule.Enabled;
    public bool RequiresFreshCache => false; // đọc trực tiếp CRM

    public async Task<WorkflowResult> ExecuteAsync(WorkflowContext ctx, CancellationToken ct)
    {
        var r = await approvals.GetPendingAsync(ct);
        if (r.Error is not null) throw new InvalidOperationException($"Không đọc được hộp phê duyệt CRM: {r.Error}"); // engine thử lại

        var hours = options.Value.ApprovalReminder.StaleHours;
        var now = clock.UtcNow;
        var stale = r.Items.Where(i => i.WaitingSinceUtc is { } w && now - w >= TimeSpan.FromHours(hours)).ToList();
        if (stale.Count == 0) return WorkflowResult.Skipped($"Không có yêu cầu chờ quá {hours} giờ (tổng đang chờ: {r.Total}).");
        if (!ctx.CanNotify) return WorkflowResult.Skipped("Chưa liên kết Zalo.");

        var sb = new StringBuilder($"📝 {stale.Count} yêu cầu đã chờ bạn xử lý hơn {hours} giờ\n");
        foreach (var a in stale.Take(WorkflowText.MaxLines))
        {
            var by = a.RequestedBy is null ? "" : $" – {a.RequestedBy}";
            sb.AppendLine($"• {a.TargetRef ?? a.TargetType} {a.Title}{by} – chờ {WorkflowText.Waiting(now - a.WaitingSinceUtc!.Value)}");
        }
        if (stale.Count > WorkflowText.MaxLines) sb.AppendLine($"…và {stale.Count - WorkflowText.MaxLines} yêu cầu khác.");
        sb.Append("Xử lý trên CRM (bot không duyệt thay). Gõ /choduyet để xem tất cả.");
        await notifications.EnqueueAsync(new NotificationRequest(ctx.IdempotencyKey(), ctx.Category, sb.ToString()), ct);
        return WorkflowResult.Sent($"{stale.Count}/{r.Total} yêu cầu chờ quá {hours} giờ.");
    }
}

/// <summary>W5 – Báo cáo tuần gửi qua Zalo (tóm tắt) và lưu Excel trên máy.</summary>
public sealed class WeeklyReportWorkflow(
    ReportService reports, IReportExporter exporter, INotificationService notifications, LocalClock clock,
    IOptions<WorkflowOptions> options) : IWorkflow
{
    public string Key => "weekly-report";
    public string Name => "Báo cáo tuần";
    public WorkflowTriggerKind TriggerKind => WorkflowTriggerKind.Schedule;
    public ScheduleOptions Schedule => options.Value.WeeklyReport;
    public bool Enabled => Schedule.Enabled;
    public bool RequiresFreshCache => true;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowContext ctx, CancellationToken ct)
    {
        if (!ctx.CanNotify && !options.Value.WeeklyReport.SaveExcel) return WorkflowResult.Skipped("Chưa liên kết Zalo.");
        var report = await reports.BuildWeeklyAsync(ctx.Owner, ctx.Today, includeApprovals: true, ct);
        var text = ReportText.Weekly(report, clock.ToLocal);
        string? path = null;
        if (options.Value.WeeklyReport.SaveExcel)
        {
            path = await exporter.ExportWeeklyAsync(report, ct);
            text += $"\n\n💾 File Excel đã lưu trên máy tính: {path}";
        }
        if (!ctx.CanNotify) return WorkflowResult.Skipped($"Chưa liên kết Zalo; đã lưu Excel: {path}");

        await notifications.EnqueueAsync(new NotificationRequest(ctx.PeriodKey($"{report.WeekStart:yyyy-MM-dd}"), ctx.Category, text), ct);
        return WorkflowResult.Sent(path is null ? "Đã gửi báo cáo tuần." : $"Đã gửi báo cáo tuần, Excel: {Path.GetFileName(path)}");
    }
}
