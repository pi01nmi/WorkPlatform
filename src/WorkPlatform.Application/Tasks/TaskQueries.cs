using Microsoft.EntityFrameworkCore;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Domain.Crm;

namespace WorkPlatform.Application.Tasks;

/// <summary>Today: đang trong khoảng thực hiện hôm nay · Overdue: quá hạn · Upcoming: hạn trong N ngày tới ·
/// NotStarted: chưa bắt đầu · AllOpen: mọi việc chưa xong.</summary>
public enum TaskRange { Today, Overdue, Upcoming, NotStarted, AllOpen }

public sealed record TaskItem(string ProjectCode, string ProjectName, string? WbsCode, string Name, string Status,
    DateOnly? PlannedStart, DateOnly? PlannedEnd, decimal ProgressPercent, int DaysLate);

public sealed record TaskListResult(IReadOnlyList<TaskItem> Items, DateTimeOffset? DataAsOfUtc);

/// <summary>Truy vấn việc WBS từ cache cục bộ (đã đồng bộ từ CRM). Chỉ tính việc loại Task của dự án đang chạy.</summary>
public sealed class TaskQueries(IPlatformDbContext db)
{
    public async Task<TaskListResult> GetForUserAsync(Guid crmUserId, TaskRange range, DateOnly today, int upcomingDays, CancellationToken ct)
    {
        var projects = await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct);
        var running = projects.Where(p => p.IsRunning).ToDictionary(p => p.CrmId);
        var idText = crmUserId.ToString();

        var candidates = await db.CrmWbsNodes.AsNoTracking()
            .Where(n => !n.IsDeleted && n.Type == "Task"
                && n.Status != "Completed" && n.Status != "Cancelled" && n.Status != "NotApplicable"
                && (n.PicId == crmUserId || n.AssigneeIds.Contains(idText)))
            .ToListAsync(ct);

        var horizon = today.AddDays(upcomingDays);
        var items = candidates
            .Where(n => running.ContainsKey(n.ProjectId) && n.IsAssignedTo(crmUserId))
            .Where(n => range switch
            {
                TaskRange.Overdue => n.IsOverdue(today),
                TaskRange.Upcoming => n.PlannedEnd is { } e && e > today && e <= horizon,
                TaskRange.NotStarted => n.Status == "NotStarted",
                TaskRange.AllOpen => true,
                _ => (n.PlannedStart is null || n.PlannedStart <= today) && n.PlannedEnd is { } e2 && e2 >= today,
            })
            .Select(n => ToItem(n, running[n.ProjectId], today))
            .OrderByDescending(i => i.DaysLate).ThenBy(i => i.PlannedEnd).ThenBy(i => i.ProjectCode)
            .ToList();

        var asOf = await db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == "projects" && r.FinishedAtUtc != null && r.Status != Domain.Sync.SyncStatus.Failed)
            .OrderByDescending(r => r.FinishedAtUtc).Select(r => r.FinishedAtUtc).FirstOrDefaultAsync(ct);
        return new TaskListResult(items, asOf);
    }

    private static TaskItem ToItem(CrmWbsNode n, CrmProject p, DateOnly today) =>
        new(p.Code, p.Name, n.Code, n.Name, n.Status, n.PlannedStart, n.PlannedEnd, n.ProgressPercent,
            n.PlannedEnd is { } e && e < today ? today.DayNumber - e.DayNumber : 0);
}
