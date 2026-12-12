using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Projects;
using WorkPlatform.Domain.Crm;

namespace WorkPlatform.Application.Reports;

public sealed record ReportTask(string ProjectCode, string ProjectName, string? WbsCode, string Name, string Status,
    DateOnly? PlannedEnd, DateOnly? ActualEnd, decimal ProgressPercent, int DaysLate);

public sealed record WorkStatistics(int Open, int InProgress, int NotStarted, int Overdue, int DueThisWeek, int CompletedThisWeek,
    decimal OnTimeRateThisWeekPercent);

public sealed record WeeklyReport(
    OwnerInfo Owner, DateOnly WeekStart, DateOnly WeekEnd, DateOnly Today, WorkStatistics Stats,
    IReadOnlyList<ProjectSummary> Projects,
    IReadOnlyList<ReportTask> CompletedThisWeek, IReadOnlyList<ReportTask> Overdue, IReadOnlyList<ReportTask> UpcomingNextWeek,
    PendingApprovalsResult? Approvals, DateTimeOffset? DataAsOfUtc, DateTimeOffset GeneratedAtUtc);

/// <summary>Thống kê và báo cáo tuần cho chủ máy, tính từ cache WBS (+ hộp phê duyệt đọc trực tiếp).</summary>
public sealed class ReportService(IPlatformDbContext db, ProjectQueries projects, ApprovalQueries approvals, TimeProvider time)
{
    public async Task<WorkStatistics> GetStatisticsAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var tasks = await LoadMyTasksAsync(userId, ct);
        return ComputeStats(tasks.Select(t => t.Node), today);
    }

    public async Task<WeeklyReport> BuildWeeklyAsync(OwnerInfo owner, DateOnly today, bool includeApprovals, CancellationToken ct)
    {
        var weekStart = Common.LocalClock.WeekStart(today);
        var weekEnd = weekStart.AddDays(6);
        var tasks = await LoadMyTasksAsync(owner.CrmUserId, ct);

        ReportTask Map((CrmWbsNode Node, CrmProject Project) x) => new(x.Project.Code, x.Project.Name, x.Node.Code, x.Node.Name,
            x.Node.Status, x.Node.PlannedEnd, x.Node.ActualEnd, x.Node.ProgressPercent,
            x.Node.IsOverdue(today) ? today.DayNumber - x.Node.PlannedEnd!.Value.DayNumber : 0);

        var completed = tasks.Where(x => x.Node.Status == "Completed" && x.Node.ActualEnd is { } a && a >= weekStart && a <= weekEnd)
            .Select(Map).OrderBy(t => t.ActualEnd).ToList();
        var overdue = tasks.Where(x => x.Node.IsOverdue(today)).Select(Map).OrderByDescending(t => t.DaysLate).ToList();
        var nextWeekEnd = weekEnd.AddDays(7);
        var upcoming = tasks.Where(x => x.Node.IsOpen && x.Node.PlannedEnd is { } e && e >= today && e <= nextWeekEnd)
            .Select(Map).OrderBy(t => t.PlannedEnd).ToList();

        var asOf = await db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == "projects" && r.FinishedAtUtc != null && r.Status != Domain.Sync.SyncStatus.Failed)
            .OrderByDescending(r => r.FinishedAtUtc).Select(r => r.FinishedAtUtc).FirstOrDefaultAsync(ct);

        return new WeeklyReport(owner, weekStart, weekEnd, today, ComputeStats(tasks.Select(t => t.Node), today),
            await projects.GetMyProjectsAsync(owner.CrmUserId, today, ct), completed, overdue, upcoming,
            includeApprovals ? await approvals.GetPendingAsync(ct) : null, asOf, time.GetUtcNow());
    }

    private async Task<List<(CrmWbsNode Node, CrmProject Project)>> LoadMyTasksAsync(Guid userId, CancellationToken ct)
    {
        var running = (await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct))
            .Where(p => p.IsRunning).ToDictionary(p => p.CrmId);
        var idText = userId.ToString();
        var nodes = await db.CrmWbsNodes.AsNoTracking()
            .Where(n => !n.IsDeleted && n.Type == "Task" && (n.PicId == userId || n.AssigneeIds.Contains(idText)))
            .ToListAsync(ct);
        return nodes.Where(n => running.ContainsKey(n.ProjectId) && n.IsAssignedTo(userId))
            .Select(n => (n, running[n.ProjectId])).ToList();
    }

    internal static WorkStatistics ComputeStats(IEnumerable<CrmWbsNode> nodes, DateOnly today)
    {
        var list = nodes.ToList();
        var weekStart = Common.LocalClock.WeekStart(today);
        var weekEnd = weekStart.AddDays(6);
        var open = list.Where(n => n.IsOpen).ToList();
        var completedWeek = list.Where(n => n.Status == "Completed" && n.ActualEnd is { } a && a >= weekStart && a <= weekEnd).ToList();
        var onTime = completedWeek.Count(n => n.PlannedEnd is null || n.ActualEnd <= n.PlannedEnd);
        return new WorkStatistics(
            open.Count,
            open.Count(n => n.Status == "InProgress"),
            open.Count(n => n.Status == "NotStarted"),
            open.Count(n => n.IsOverdue(today)),
            open.Count(n => n.PlannedEnd is { } e && e >= today && e <= weekEnd),
            completedWeek.Count,
            completedWeek.Count == 0 ? 0 : Math.Round(100m * onTime / completedWeek.Count, 0));
    }
}

/// <summary>Định dạng báo cáo thành tin nhắn ngắn cho Zalo.</summary>
public static class ReportText
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static string Stats(WorkStatistics s, DateOnly today) =>
        $"""
        📊 Thống kê việc của bạn (tuần {LocalWeek(today)})
        • Đang mở: {s.Open} (đang làm {s.InProgress}, chưa bắt đầu {s.NotStarted})
        • Quá hạn: {s.Overdue}
        • Đến hạn trong tuần này: {s.DueThisWeek}
        • Hoàn thành tuần này: {s.CompletedThisWeek} (đúng hạn {s.OnTimeRateThisWeekPercent:0}%)
        """;

    public static string Weekly(WeeklyReport r, Func<DateTimeOffset, DateTime> toLocal)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🗓️ Báo cáo tuần {r.WeekStart.ToString("dd/MM", Vi)}–{r.WeekEnd.ToString("dd/MM/yyyy", Vi)} – {r.Owner.FullName}");
        sb.AppendLine();
        sb.AppendLine(Stats(r.Stats, r.Today));
        sb.AppendLine();
        sb.AppendLine($"✅ Đã hoàn thành tuần này: {r.CompletedThisWeek.Count}");
        foreach (var t in r.CompletedThisWeek.Take(8)) sb.AppendLine($"• [{t.ProjectCode}] {t.WbsCode} {t.Name}");
        sb.AppendLine($"⏰ Quá hạn: {r.Overdue.Count}");
        foreach (var t in r.Overdue.Take(8)) sb.AppendLine($"• [{t.ProjectCode}] {t.WbsCode} {t.Name} – trễ {t.DaysLate} ngày");
        sb.AppendLine($"📅 Đến hạn tới hết tuần sau: {r.UpcomingNextWeek.Count}");
        foreach (var t in r.UpcomingNextWeek.Take(8)) sb.AppendLine($"• [{t.ProjectCode}] {t.WbsCode} {t.Name} – hạn {t.PlannedEnd?.ToString("dd/MM", Vi)}");
        sb.AppendLine($"📁 Dự án tham gia: {r.Projects.Count}");
        foreach (var p in r.Projects.Take(8))
            sb.AppendLine($"• {p.Code} {HealthIcon(p.ScheduleHealth)} {p.ProgressPercent:0}% – mở {p.OpenTasks}, trễ {p.OverdueTasks}{(p.IsLeader ? " (leader)" : "")}");
        if (r.Approvals is { } a)
            sb.AppendLine(a.Error is null ? $"📝 Chờ bạn xử lý: {a.Total} yêu cầu" : "📝 Chờ xử lý: không đọc được từ CRM");
        if (r.DataAsOfUtc is { } asOf) sb.AppendLine($"(Dữ liệu CRM lúc {toLocal(asOf):HH:mm dd/MM})");
        return sb.ToString().TrimEnd();
    }

    public static string HealthIcon(string? h) => h switch
    {
        "OnTrack" or "Green" or "Completed" => "🟢",
        "AtRisk" or "Amber" => "🟡",
        "Late" or "Red" => "🔴",
        _ => "⚪",
    };

    private static string LocalWeek(DateOnly today)
    {
        var s = Common.LocalClock.WeekStart(today);
        return $"{s.ToString("dd/MM", Vi)}–{s.AddDays(6).ToString("dd/MM", Vi)}";
    }
}

/// <summary>Xuất báo cáo ra file (Excel). Triển khai ở Infrastructure.</summary>
public interface IReportExporter
{
    /// <summary>Ghi file và trả đường dẫn đầy đủ.</summary>
    Task<string> ExportWeeklyAsync(WeeklyReport report, CancellationToken ct);
}
