using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Crm;
using WorkPlatform.Domain.Crm;

namespace WorkPlatform.Application.Projects;

public sealed record ProjectSummary(Guid Id, string Code, string Name, string? CustomerName, string? ScheduleHealth,
    decimal ProgressPercent, DateOnly? PlannedEnd, bool IsLeader, int OpenTasks, int OverdueTasks);

public sealed record ProjectStatus(
    ProjectSummary Project, int CompletedTasks, int TotalTasks, int DueNext7Days,
    IReadOnlyList<(string? Code, string Name, DateOnly? PlannedEnd, int DaysLate)> TopOverdue,
    CrmPortfolioItemDto? Portfolio, string? PortfolioError, DateTimeOffset? DataAsOfUtc);

/// <summary>Truy vấn dự án: dữ liệu WBS từ cache, đèn sức khỏe tổng hợp đọc trực tiếp từ portfolio CRM (nếu được).</summary>
public sealed class ProjectQueries(IPlatformDbContext db, ICrmClient crm, ILogger<ProjectQueries> logger)
{
    /// <summary>Dự án đang chạy mà người dùng là leader, thành viên hoặc có việc được giao.</summary>
    public async Task<IReadOnlyList<ProjectSummary>> GetMyProjectsAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var (projects, nodes) = await LoadAsync(ct);
        var memberOf = await db.CrmProjectMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.ProjectId).ToListAsync(ct);
        return projects
            .Where(p => p.LeaderId == userId || memberOf.Contains(p.CrmId) || nodes.Any(n => n.ProjectId == p.CrmId && n.IsAssignedTo(userId)))
            .Select(p => Summarize(p, nodes, userId, today))
            .OrderByDescending(s => s.OverdueTasks).ThenBy(s => s.Code)
            .ToList();
    }

    /// <summary>Tìm dự án theo mã (khớp chính xác trước) hoặc một phần mã/tên. Chỉ trong các dự án chưa bị xóa.</summary>
    public async Task<IReadOnlyList<CrmProject>> FindAsync(string query, CancellationToken ct)
    {
        var q = query.Trim().ToLowerInvariant();
        var all = await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct);
        var exact = all.Where(p => p.Code.ToLowerInvariant() == q).ToList();
        if (exact.Count > 0) return exact;
        return all.Where(p => p.Code.ToLowerInvariant().Contains(q) || p.Name.ToLowerInvariant().Contains(q))
            .OrderByDescending(p => p.IsRunning).ThenBy(p => p.Code).Take(10).ToList();
    }

    public async Task<ProjectStatus> GetStatusAsync(Guid projectId, Guid? userId, DateOnly today, CancellationToken ct)
    {
        var project = await db.CrmProjects.AsNoTracking().SingleAsync(p => p.CrmId == projectId, ct);
        var nodes = await db.CrmWbsNodes.AsNoTracking()
            .Where(n => n.ProjectId == projectId && !n.IsDeleted && n.Type == "Task").ToListAsync(ct);
        var summary = Summarize(project, nodes, userId ?? Guid.Empty, today);

        CrmPortfolioItemDto? portfolio = null;
        string? error = null;
        try
        {
            portfolio = (await crm.GetPortfolioAsync(ct)).Items.FirstOrDefault(i => i.ProjectId == projectId);
        }
        catch (CrmApiException ex)
        {
            error = ex.Message;
            logger.LogWarning("Không đọc được portfolio CRM: {Code}", ex.ErrorCode);
        }

        var overdue = nodes.Where(n => n.IsOverdue(today))
            .Select(n => (n.Code, n.Name, n.PlannedEnd, today.DayNumber - n.PlannedEnd!.Value.DayNumber))
            .OrderByDescending(x => x.Item4).Take(5).ToList();
        return new ProjectStatus(summary,
            nodes.Count(n => n.Status == "Completed"), nodes.Count,
            nodes.Count(n => n.IsOpen && n.PlannedEnd is { } e && e >= today && e <= today.AddDays(7)),
            overdue, portfolio, error, project.DetailSyncedAtUtc);
    }

    private async Task<(List<CrmProject>, List<CrmWbsNode>)> LoadAsync(CancellationToken ct)
    {
        var projects = (await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct)).Where(p => p.IsRunning).ToList();
        var ids = projects.Select(p => p.CrmId).ToList();
        var nodes = await db.CrmWbsNodes.AsNoTracking().Where(n => !n.IsDeleted && n.Type == "Task" && ids.Contains(n.ProjectId)).ToListAsync(ct);
        return (projects, nodes);
    }

    private static ProjectSummary Summarize(CrmProject p, IEnumerable<CrmWbsNode> nodes, Guid userId, DateOnly today)
    {
        var mine = nodes.Where(n => n.ProjectId == p.CrmId).ToList();
        return new ProjectSummary(p.CrmId, p.Code, p.Name, p.CustomerName, p.ScheduleHealth, p.ProgressPercent, p.PlannedEnd,
            p.LeaderId == userId, mine.Count(n => n.IsOpen), mine.Count(n => n.IsOverdue(today)));
    }
}
