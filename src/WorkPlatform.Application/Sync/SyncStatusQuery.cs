using Microsoft.EntityFrameworkCore;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Domain.Sync;

namespace WorkPlatform.Application.Sync;

public sealed record SyncRunInfo(string Kind, SyncStatus Status, DateTimeOffset StartedAtUtc, DateTimeOffset? FinishedAtUtc,
    int ItemsRead, int ItemsAdded, int ItemsChanged, int ItemsRemoved, int ErrorCount);

public sealed record CacheStats(int ActiveUsers, int Departments, int Projects, int RunningProjects, int OpenWbsTasks);

public sealed record SyncStatusReport(IReadOnlyList<SyncRunInfo> LastRuns, CacheStats Cache);

/// <summary>Truy vấn chỉ đọc trạng thái đồng bộ và quy mô cache (dùng cho MCP và màn hình trạng thái).</summary>
public sealed class SyncStatusQuery(IPlatformDbContext db)
{
    public async Task<SyncStatusReport> GetAsync(CancellationToken ct)
    {
        var runs = await db.SyncRuns.AsNoTracking().Include(r => r.Errors).ToListAsync(ct);
        var last = runs
            .GroupBy(r => r.Kind)
            .Select(g => g.OrderByDescending(r => r.StartedAtUtc).First())
            .Select(r => new SyncRunInfo(r.Kind, r.Status, r.StartedAtUtc, r.FinishedAtUtc,
                r.ItemsRead, r.ItemsAdded, r.ItemsChanged, r.ItemsRemoved, r.Errors.Count))
            .OrderBy(r => r.Kind)
            .ToList();

        var projects = await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct);
        var stats = new CacheStats(
            await db.CrmUsers.CountAsync(u => !u.IsDeleted && u.IsActive, ct),
            await db.CrmDepartments.CountAsync(d => !d.IsDeleted, ct),
            projects.Count,
            projects.Count(p => p.IsRunning),
            await db.CrmWbsNodes.CountAsync(n => !n.IsDeleted && n.Type == "Task"
                && n.Status != "Completed" && n.Status != "Cancelled" && n.Status != "NotApplicable", ct));
        return new SyncStatusReport(last, stats);
    }
}
