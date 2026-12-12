using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Projects;
using WorkPlatform.Application.Reports;
using WorkPlatform.Application.Tasks;

namespace WorkPlatform.Mcp;

/// <summary>
/// Tool nghiệp vụ cho Claude Desktop (Phase 9, theo CRM_Analysis/11 §5 và 18). Tất cả CHỈ ĐỌC dữ liệu CRM:
/// không duyệt/từ chối, không cập nhật tiến độ, không gửi tin. Phạm vi là chủ máy (Owner:CrmUserName) và
/// những gì tài khoản CRM đã cấu hình được phép xem. Mỗi kết quả ghi rõ nguồn ("cache" hoặc "crm-live") và thời điểm dữ liệu.
/// </summary>
[McpServerToolType]
public sealed class WorkTools(
    ToolRunner runner, OwnerResolver owner, LocalClock clock,
    TaskQueries tasks, ApprovalQueries approvals, ProjectQueries projects,
    ReportService reports, IReportExporter exporter, IPlatformDbContext db)
{
    private static readonly string[] Ranges = ["today", "overdue", "upcoming", "not_started", "all_open"];

    [McpServerTool(Name = "get_my_tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lấy công việc WBS (loại Task, dự án đang chạy) được giao cho chính người dùng. Dùng khi hỏi " +
                 "'hôm nay tôi có việc gì', 'việc quá hạn', 'việc sắp đến hạn', 'việc chưa bắt đầu'. Dữ liệu từ bộ nhớ đệm đồng bộ CRM.")]
    public Task<CallToolResult> GetMyTasks(
        [Description("today = việc đang trong khoảng thực hiện hôm nay; overdue = quá hạn; upcoming = hạn trong 'days' ngày tới; " +
                     "not_started = chưa bắt đầu; all_open = mọi việc chưa xong.")] string range = "today",
        [Description("Số ngày tới, chỉ dùng với range=upcoming (1–30, mặc định 7).")] int? days = null,
        CancellationToken ct = default) =>
        runner.RunAsync("get_my_tasks", new { range, days }, async () =>
        {
            var r = (range ?? "").Trim().ToLowerInvariant();
            if (!Ranges.Contains(r)) throw new ToolUserException($"range không hợp lệ: '{range}'. Chọn một trong: {string.Join(", ", Ranges)}.");
            var d = days ?? 7;
            if (d is < 1 or > 30) throw new ToolUserException("days phải trong khoảng 1–30.");
            var taskRange = r switch
            {
                "overdue" => TaskRange.Overdue,
                "upcoming" => TaskRange.Upcoming,
                "not_started" => TaskRange.NotStarted,
                "all_open" => TaskRange.AllOpen,
                _ => TaskRange.Today,
            };

            var me = await ToolRunner.RequireOwnerAsync(owner, ct);
            var today = clock.Today;
            var result = await tasks.GetForUserAsync(me.CrmUserId, taskRange, today, d, ct);
            var items = result.Items.Take(ToolRunner.MaxItems).Select(t => new
            {
                project = t.ProjectCode, projectName = t.ProjectName, wbsCode = t.WbsCode, name = t.Name, status = t.Status,
                plannedStart = t.PlannedStart, plannedEnd = t.PlannedEnd, progressPercent = t.ProgressPercent,
                daysLate = t.DaysLate > 0 ? t.DaysLate : (int?)null,
            }).ToList();
            return new
            {
                user = me.FullName, range = r, days = taskRange == TaskRange.Upcoming ? d : (int?)null, today,
                source = "cache", dataAsOf = Local(result.DataAsOfUtc),
                total = result.Items.Count, truncated = result.Items.Count > items.Count, items,
            };
        }, ct);

    [McpServerTool(Name = "get_pending_approvals", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Liệt kê yêu cầu/đơn từ/báo cáo đang chờ người dùng xử lý trên CRM (đọc trực tiếp, cũ nhất trước). " +
                 "Chỉ xem: không thể duyệt hay từ chối qua công cụ này, người dùng phải thao tác trên CRM.")]
    public Task<CallToolResult> GetPendingApprovals(
        [Description("Lọc theo loại đối tượng CRM (vd OperationalRequest, ProjectReport). Bỏ trống = tất cả.")] string? type = null,
        CancellationToken ct = default) =>
        runner.RunAsync("get_pending_approvals", new { type }, async () =>
        {
            var r = await approvals.GetPendingAsync(ct);
            if (r.Error is not null) throw new ToolUserException($"Không đọc được hộp phê duyệt CRM: {r.Error}");
            var filtered = string.IsNullOrWhiteSpace(type)
                ? r.Items
                : r.Items.Where(i => string.Equals(i.TargetType, type.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var items = filtered.Take(ToolRunner.MaxItems).Select(i => new
            {
                type = i.TargetType, reference = i.TargetRef, title = i.Title, step = i.StepName, requestedBy = i.RequestedBy,
                waitingSince = Local(i.WaitingSinceUtc), pendingSteps = i.PendingTaskCount,
            }).ToList();
            return new
            {
                source = "crm-live", fetchedAt = Local(r.FetchedAtUtc), total = filtered.Count, totalAllTypes = r.Total,
                countsByType = r.CountsByType, truncated = filtered.Count > items.Count, items,
                note = "Danh sách theo danh tính của thông tin đăng nhập CRM đã cấu hình. Duyệt/từ chối phải làm trên CRM.",
            };
        }, ct);

    [McpServerTool(Name = "get_my_projects", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Danh sách dự án đang chạy mà người dùng là leader, thành viên hoặc có việc được giao: tiến độ %, đèn lịch, " +
                 "số việc mở và quá hạn. Dùng để tổng quan hoặc để lấy mã dự án trước khi gọi get_project_status.")]
    public Task<CallToolResult> GetMyProjects(CancellationToken ct = default) =>
        runner.RunAsync("get_my_projects", null, async () =>
        {
            var me = await ToolRunner.RequireOwnerAsync(owner, ct);
            var list = await projects.GetMyProjectsAsync(me.CrmUserId, clock.Today, ct);
            var items = list.Take(ToolRunner.MaxItems).Select(ProjectDto).ToList();
            return new
            {
                user = me.FullName, source = "cache", dataAsOf = Local(await LastProjectSyncAsync(ct)),
                total = list.Count, truncated = list.Count > items.Count, items,
            };
        }, ct);

    [McpServerTool(Name = "find_projects", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tìm dự án theo mã hoặc một phần tên (mã khớp chính xác được ưu tiên, tối đa 10 kết quả), " +
                 "trong phạm vi dữ liệu CRM tài khoản được xem. Dùng khi người dùng nhắc tên dự án mà chưa rõ mã.")]
    public Task<CallToolResult> FindProjects(
        [Description("Mã dự án (vd DA-2026-001) hoặc một phần tên.")] string query,
        CancellationToken ct = default) =>
        runner.RunAsync("find_projects", new { query }, async () =>
        {
            var q = RequireQuery(query);
            var found = await projects.FindAsync(q, ct);
            return new
            {
                query = q, source = "cache", total = found.Count,
                items = found.Select(p => new
                {
                    code = p.Code, name = p.Name, customer = p.CustomerName, running = p.IsRunning,
                    lifecycle = p.LifecycleBucket, progressPercent = p.ProgressPercent, plannedEnd = p.PlannedEnd,
                }).ToList(),
            };
        }, ct);

    [McpServerTool(Name = "get_project_status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tình trạng chi tiết một dự án: tiến độ, hạn, số việc hoàn thành/quá hạn/đến hạn 7 ngày, 5 việc trễ nhất " +
                 "(từ cache) và đèn sức khỏe tổng hợp, tiến độ kế hoạch/thực tế, vấn đề mở (đọc trực tiếp portfolio CRM).")]
    public Task<CallToolResult> GetProjectStatus(
        [Description("Mã dự án hoặc một phần tên. Nếu khớp nhiều dự án, công cụ trả danh sách để chọn lại.")] string project,
        CancellationToken ct = default) =>
        runner.RunAsync("get_project_status", new { project }, async () =>
        {
            var q = RequireQuery(project);
            var found = await projects.FindAsync(q, ct);
            if (found.Count == 0) throw new ToolUserException($"Không tìm thấy dự án khớp '{q}'.");
            if (found.Count > 1)
                return new
                {
                    ambiguous = true, message = "Có nhiều dự án khớp, hãy hỏi lại người dùng hoặc gọi lại với mã chính xác.",
                    candidates = found.Select(p => new { code = p.Code, name = p.Name, running = p.IsRunning }).ToList(),
                };

            var me = await owner.GetAsync(ct);
            var today = clock.Today;
            var st = await projects.GetStatusAsync(found[0].CrmId, me?.CrmUserId, today, ct);
            var pf = st.Portfolio;
            return new
            {
                today,
                project = ProjectDto(st.Project),
                running = found[0].IsRunning,
                tasks = new { completed = st.CompletedTasks, total = st.TotalTasks, overdue = st.Project.OverdueTasks, dueNext7Days = st.DueNext7Days },
                topOverdue = st.TopOverdue.Select(t => new { wbsCode = t.Code, name = t.Name, plannedEnd = t.PlannedEnd, daysLate = t.DaysLate }).ToList(),
                cache = new { source = "cache", dataAsOf = Local(st.DataAsOfUtc) },
                portfolio = pf is null ? null : new
                {
                    source = "crm-live",
                    health = pf.Health, plannedPercent = pf.PlannedPercent, actualPercent = pf.ActualPercent,
                    behindPoints = pf.BehindPoints, overdueDays = pf.OverdueDays, remainingDays = pf.RemainingDays,
                    lateNodes = pf.LateNodeCount, openIssues = pf.IssueOpen, workdaysSinceUpdate = pf.WorkdaysSinceUpdate,
                    assessment = pf.Assessment,
                },
                portfolioNote = pf is not null ? null
                    : st.PortfolioError is not null ? $"Không đọc được portfolio CRM: {st.PortfolioError}"
                    : "Dự án không có trong portfolio CRM của tài khoản này (không có đèn sức khỏe tổng hợp).",
            };
        }, ct);

    [McpServerTool(Name = "find_employees", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tìm nhân viên theo tên, tên đăng nhập hoặc mã nhân viên trong danh bạ CRM đã đồng bộ (tối đa 20). " +
                 "Chỉ trả họ tên, tên đăng nhập, mã NV, phòng ban, vai trò, trạng thái; không trả email/số điện thoại.")]
    public Task<CallToolResult> FindEmployees(
        [Description("Một phần họ tên, tên đăng nhập hoặc mã nhân viên.")] string query,
        CancellationToken ct = default) =>
        runner.RunAsync("find_employees", new { query }, async () =>
        {
            var q = RequireQuery(query).ToLowerInvariant();
            var users = await db.CrmUsers.AsNoTracking().Where(u => !u.IsDeleted).ToListAsync(ct);
            var departments = await db.CrmDepartments.AsNoTracking().ToDictionaryAsync(d => d.Code, d => d.Name, ct);
            var matches = users
                .Where(u => u.FullName.ToLowerInvariant().Contains(q) || u.UserName.ToLowerInvariant().Contains(q)
                            || (u.EmployeeCode ?? "").ToLowerInvariant().Contains(q))
                .OrderByDescending(u => u.IsActive).ThenBy(u => u.FullName).ToList();
            var items = matches.Take(20).Select(u => new
            {
                fullName = u.FullName, userName = u.UserName, employeeCode = u.EmployeeCode,
                department = u.DepartmentCode is { } c ? departments.GetValueOrDefault(c, c) : null,
                roles = u.Roles.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                active = u.IsActive,
            }).ToList();
            return new { query, source = "cache", total = matches.Count, truncated = matches.Count > items.Count, items };
        }, ct);

    [McpServerTool(Name = "get_work_statistics", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Thống kê việc của người dùng trong tuần hiện tại (thứ Hai–Chủ nhật): đang mở, đang làm, chưa bắt đầu, " +
                 "quá hạn, đến hạn trong tuần, hoàn thành trong tuần và tỉ lệ hoàn thành đúng hạn.")]
    public Task<CallToolResult> GetWorkStatistics(CancellationToken ct = default) =>
        runner.RunAsync("get_work_statistics", null, async () =>
        {
            var me = await ToolRunner.RequireOwnerAsync(owner, ct);
            var today = clock.Today;
            var weekStart = LocalClock.WeekStart(today);
            var s = await reports.GetStatisticsAsync(me.CrmUserId, today, ct);
            return new
            {
                user = me.FullName, week = new { from = weekStart, to = weekStart.AddDays(6) }, today,
                source = "cache", dataAsOf = Local(await LastProjectSyncAsync(ct)), statistics = s,
            };
        }, ct);

    [McpServerTool(Name = "generate_work_report", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Tạo báo cáo tuần của người dùng (thống kê, việc hoàn thành tuần này, quá hạn, đến hạn tới hết tuần sau, " +
                 "dự án, số yêu cầu chờ xử lý). format=text trả nội dung; format=excel lưu thêm file .xlsx trên máy tính " +
                 "này và trả đường dẫn. Không gửi báo cáo cho ai.")]
    public Task<CallToolResult> GenerateWorkReport(
        [Description("text (mặc định) hoặc excel.")] string format = "text",
        CancellationToken ct = default) =>
        runner.RunAsync("generate_work_report", new { format }, async () =>
        {
            var f = (format ?? "").Trim().ToLowerInvariant();
            if (f is not ("text" or "excel")) throw new ToolUserException("format chỉ nhận 'text' hoặc 'excel'.");
            var me = await ToolRunner.RequireOwnerAsync(owner, ct);
            var report = await reports.BuildWeeklyAsync(me, clock.Today, includeApprovals: true, ct);
            var text = ReportText.Weekly(report, clock.ToLocal);
            if (f == "text") return text;
            var path = await exporter.ExportWeeklyAsync(report, ct);
            return $"{text}\n\nĐã lưu file Excel trên máy tính: {path}";
        }, ct);

    private static object ProjectDto(ProjectSummary p) => new
    {
        code = p.Code, name = p.Name, customer = p.CustomerName, scheduleHealth = p.ScheduleHealth,
        progressPercent = p.ProgressPercent, plannedEnd = p.PlannedEnd, iAmLeader = p.IsLeader,
        openTasks = p.OpenTasks, overdueTasks = p.OverdueTasks,
    };

    private static string RequireQuery(string? query)
    {
        var q = query?.Trim() ?? "";
        if (q.Length is < 2 or > 100) throw new ToolUserException("Từ khóa tìm kiếm phải dài 2–100 ký tự.");
        return q;
    }

    private string? Local(DateTimeOffset? utc) => utc is { } u ? clock.ToLocal(u).ToString("yyyy-MM-dd HH:mm") + " (giờ VN)" : null;

    private Task<DateTimeOffset?> LastProjectSyncAsync(CancellationToken ct) =>
        db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == "projects" && r.FinishedAtUtc != null && r.Status != Domain.Sync.SyncStatus.Failed)
            .OrderByDescending(r => r.FinishedAtUtc).Select(r => r.FinishedAtUtc).FirstOrDefaultAsync(ct);
}
