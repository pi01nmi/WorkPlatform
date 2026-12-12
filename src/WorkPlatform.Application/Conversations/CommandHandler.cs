using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Meals;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Projects;
using WorkPlatform.Application.Reports;
using WorkPlatform.Application.Sync;
using WorkPlatform.Application.Tasks;

namespace WorkPlatform.Application.Conversations;

/// <summary>Lệnh nhanh trên Zalo (không dùng AI). Chỉ phục vụ chat đã liên kết với chủ máy.</summary>
public sealed class CommandHandler(
    TaskQueries tasks,
    SyncStatusQuery syncStatus,
    OwnerResolver ownerResolver,
    ApprovalQueries approvals,
    ProjectQueries projects,
    ReportService reports,
    IReportExporter exporter,
    MealQueries meals,
    IMealImageStore mealImages,
    IOptions<MealOptions> mealOptions,
    Workflows.WorkflowStatusQuery workflowStatus,
    LocalClock clock)
{
    public const string Help =
        """
        Các lệnh:
        /homnay – việc đang làm hôm nay và việc quá hạn
        /quahan – việc quá hạn
        /sapden [n] – việc đến hạn trong n ngày tới (mặc định 3)
        /choduyet – yêu cầu đang chờ bạn xử lý
        /duan [mã hoặc tên] – dự án của bạn / tình trạng một dự án
        /thongke – thống kê việc của bạn
        /baocao – báo cáo tuần (thêm "excel" để lưu file Excel trên máy)
        /thucdon [mai | dd/MM] – thực đơn suất ăn và đăng ký của bạn
        /trangthai – trạng thái đồng bộ dữ liệu CRM
        /tudong – nhắc việc tự động: lịch và lần chạy gần nhất
        /huylienket – hủy liên kết Zalo này
        /trogiup – danh sách lệnh
        """;

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<string> HandleAsync(string command, string[] args, CancellationToken ct)
    {
        switch (command)
        {
            case "/trogiup" or "/help" or "/start":
                return Help;
            case "/trangthai":
                return await StatusAsync(ct);
            case "/tudong":
                return await workflowStatus.FormatAsync(ct);
            case "/choduyet":
                return await PendingApprovalsAsync(ct);
            case "/thucdon" or "/suatan":
                return await MealAsync(args, ct);
            case "/homnay" or "/quahan" or "/sapden" or "/duan" or "/thongke" or "/baocao":
                break;
            default:
                return "Tôi chưa hiểu lệnh này.\n\n" + Help;
        }

        var owner = await ownerResolver.GetAsync(ct);
        if (owner is null)
            return "Chưa xác định được tài khoản CRM của bạn. Hãy đặt Owner:CrmUserName trong appsettings.json rồi khởi động lại dịch vụ.";
        Guid? me = owner.CrmUserId;
        var today = Today();

        if (command == "/duan") return await ProjectsAsync(owner.CrmUserId, string.Join(' ', args), today, ct);
        if (command == "/thongke") return ReportText.Stats(await reports.GetStatisticsAsync(owner.CrmUserId, today, ct), today);
        if (command == "/baocao")
        {
            var excel = args.Any(a => a.Equals("excel", StringComparison.OrdinalIgnoreCase));
            var report = await reports.BuildWeeklyAsync(owner, today, includeApprovals: true, ct);
            var text = ReportText.Weekly(report, ToLocal);
            if (!excel) return text;
            var path = await exporter.ExportWeeklyAsync(report, ct);
            return text + $"\n\n💾 Đã lưu file Excel trên máy tính: {path}";
        }

        if (command == "/quahan")
        {
            var r = await tasks.GetForUserAsync(me!.Value, TaskRange.Overdue, today, 0, ct);
            return Format("⏰ Việc quá hạn", r, "Không có việc quá hạn. 👍");
        }
        if (command == "/sapden")
        {
            var days = args.Length > 0 && int.TryParse(args[0], out var d) ? Math.Clamp(d, 1, 30) : 3;
            var r = await tasks.GetForUserAsync(me!.Value, TaskRange.Upcoming, today, days, ct);
            return Format($"📅 Việc đến hạn trong {days} ngày tới", r, $"Không có việc nào đến hạn trong {days} ngày tới.");
        }

        var overdue = await tasks.GetForUserAsync(me!.Value, TaskRange.Overdue, today, 0, ct);
        var todays = await tasks.GetForUserAsync(me!.Value, TaskRange.Today, today, 0, ct);
        var sb = new StringBuilder();
        sb.AppendLine(Format($"📋 Việc hôm nay ({today.ToString("dd/MM", Vi)})", todays with { DataAsOfUtc = null }, "Không có việc nào trong kỳ hôm nay."));
        sb.AppendLine();
        sb.Append(Format("⏰ Quá hạn", overdue, "Không có việc quá hạn."));
        return sb.ToString();
    }

    private string Format(string title, TaskListResult r, string empty)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{title}: {r.Items.Count}");
        if (r.Items.Count == 0) sb.AppendLine(empty);
        foreach (var t in r.Items.Take(15))
        {
            var due = t.PlannedEnd?.ToString("dd/MM", Vi) ?? "?";
            var late = t.DaysLate > 0 ? $" – trễ {t.DaysLate} ngày" : "";
            sb.AppendLine($"• [{t.ProjectCode}] {t.WbsCode} {t.Name} – hạn {due}{late} – {t.ProgressPercent:0}%");
        }
        if (r.Items.Count > 15) sb.AppendLine($"…và {r.Items.Count - 15} việc khác.");
        if (r.DataAsOfUtc is { } asOf) sb.AppendLine($"(Dữ liệu CRM lúc {ToLocal(asOf):HH:mm dd/MM})");
        return sb.ToString().TrimEnd();
    }

    private async Task<string> StatusAsync(CancellationToken ct)
    {
        var s = await syncStatus.GetAsync(ct);
        var sb = new StringBuilder("🔄 Trạng thái đồng bộ CRM\n");
        foreach (var r in s.LastRuns)
            sb.AppendLine($"• {r.Kind}: {r.Status} lúc {ToLocal(r.FinishedAtUtc ?? r.StartedAtUtc):HH:mm dd/MM} (lỗi: {r.ErrorCount})");
        if (s.LastRuns.Count == 0) sb.AppendLine("• Chưa đồng bộ lần nào.");
        sb.Append($"Dự án đang chạy: {s.Cache.RunningProjects}/{s.Cache.Projects} · Việc mở: {s.Cache.OpenWbsTasks} · Người dùng: {s.Cache.ActiveUsers}");
        return sb.ToString();
    }

    private async Task<string> PendingApprovalsAsync(CancellationToken ct)
    {
        var r = await approvals.GetPendingAsync(ct);
        if (r.Error is not null) return $"Không đọc được yêu cầu chờ duyệt từ CRM: {r.Error}";
        var sb = new StringBuilder($"📝 Yêu cầu chờ bạn xử lý: {r.Total}\n");
        if (r.Total == 0) sb.AppendLine("Không có yêu cầu nào. 👍");
        foreach (var a in r.Items.Take(15))
        {
            var since = a.WaitingSinceUtc is { } w ? $" – chờ từ {ToLocal(w):dd/MM HH:mm}" : "";
            sb.AppendLine($"• [{TypeName(a.TargetType)}] {a.TargetRef} {a.Title}{(a.StepName is null ? "" : $" – bước: {a.StepName}")}{since}");
        }
        if (r.Items.Count > 15) sb.AppendLine($"…và {r.Items.Count - 15} yêu cầu khác.");
        sb.Append("Duyệt/từ chối trực tiếp trên CRM (bot không thực hiện thao tác duyệt).");
        return sb.ToString();
    }

    private async Task<string> ProjectsAsync(Guid me, string query, DateOnly today, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            var mine = await projects.GetMyProjectsAsync(me, today, ct);
            var sb = new StringBuilder($"📁 Dự án bạn tham gia (đang chạy): {mine.Count}\n");
            foreach (var p in mine.Take(15))
                sb.AppendLine($"• {p.Code} {ReportText.HealthIcon(p.ScheduleHealth)} {p.Name} – {p.ProgressPercent:0}% – mở {p.OpenTasks}, trễ {p.OverdueTasks}{(p.IsLeader ? " (leader)" : "")}");
            sb.Append("Gõ /duan <mã> để xem chi tiết.");
            return sb.ToString();
        }

        var found = await projects.FindAsync(query, ct);
        if (found.Count == 0) return $"Không tìm thấy dự án khớp \"{query}\".";
        if (found.Count > 1)
            return $"Có {found.Count} dự án khớp, gõ đúng mã:\n" + string.Join('\n', found.Select(p => $"• {p.Code} – {p.Name}"));

        var st = await projects.GetStatusAsync(found[0].CrmId, me, today, ct);
        var s = st.Project;
        var b = new StringBuilder();
        b.AppendLine($"📁 {s.Code} – {s.Name}");
        if (s.CustomerName is not null) b.AppendLine($"Khách hàng: {s.CustomerName}");
        b.AppendLine($"Tiến độ: {s.ProgressPercent:0}% · Lịch: {ReportText.HealthIcon(s.ScheduleHealth)} {s.ScheduleHealth} · Hạn: {s.PlannedEnd:dd/MM/yyyy}");
        if (st.Portfolio is { } pf)
        {
            b.AppendLine($"Sức khỏe tổng: {ReportText.HealthIcon(pf.Health?.Overall)} {pf.Health?.Overall} (kế hoạch {pf.PlannedPercent:0}% / thực tế {pf.ActualPercent:0}%)");
            if (pf.IssueOpen is > 0) b.AppendLine($"Vấn đề đang mở: {pf.IssueOpen}");
        }
        b.AppendLine($"Việc: hoàn thành {st.CompletedTasks}/{st.TotalTasks} · quá hạn {s.OverdueTasks} · đến hạn 7 ngày tới {st.DueNext7Days}");
        foreach (var o in st.TopOverdue) b.AppendLine($"• {o.Code} {o.Name} – trễ {o.DaysLate} ngày");
        if (st.DataAsOfUtc is { } asOf) b.Append($"(Dữ liệu CRM lúc {ToLocal(asOf):HH:mm dd/MM})");
        return b.ToString().TrimEnd();
    }

    private async Task<string> MealAsync(string[] args, CancellationToken ct)
    {
        var today = Today();
        if (!MealText.TryParseDay(args, today, out var date))
            return "Không hiểu ngày. Dùng: /thucdon, /thucdon mai hoặc /thucdon 15/12";

        var info = await meals.GetDayAsync(date, ct);
        string? path = null;
        string? imageError = null;
        if (info.HasMenuImage)
        {
            try
            {
                var image = await meals.GetImageAsync(date, ct);
                if (image is not null) path = await mealImages.SaveAsync(date, image, ct);
            }
            catch (Exception ex) when (ex is Crm.CrmApiException or IOException or UnauthorizedAccessException)
            {
                imageError = ex.Message;
            }
        }
        var text = MealText.Format(info, today, path, mealOptions.Value.CrmPageUrl, ToLocal);
        return imageError is null ? text : text + $"\n(Không lưu được ảnh trên máy: {imageError})";
    }

    private static string TypeName(string t) => t switch
    {
        "OperationalRequest" => "Đơn từ",
        "PaymentRequest" => "Thanh toán",
        "Project" or "ProjectRegistration" => "Dự án",
        "Report" or "ProjectReport" => "Báo cáo",
        _ => t,
    };

    private DateTime ToLocal(DateTimeOffset utc) => clock.ToLocal(utc);
    private DateOnly Today() => clock.Today;
}
