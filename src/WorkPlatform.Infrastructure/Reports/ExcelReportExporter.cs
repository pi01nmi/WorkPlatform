using ClosedXML.Excel;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Reports;

namespace WorkPlatform.Infrastructure.Reports;

public sealed class ReportOptions
{
    public const string Section = "Reports";

    /// <summary>Thư mục lưu file báo cáo. Để trống: %ProgramData%\WorkPlatform\reports.</summary>
    public string? OutputFolder { get; set; }

    public string ResolveFolder()
    {
        if (!string.IsNullOrWhiteSpace(OutputFolder)) return Path.GetFullPath(Environment.ExpandEnvironmentVariables(OutputFolder));
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "WorkPlatform", "reports");
    }
}

/// <summary>Xuất báo cáo tuần ra .xlsx (ClosedXML, không cần cài Excel).</summary>
public sealed class ExcelReportExporter(IOptions<ReportOptions> options, LocalClock clock) : IReportExporter
{
    public Task<string> ExportWeeklyAsync(WeeklyReport r, CancellationToken ct)
    {
        var folder = options.Value.ResolveFolder();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"BaoCaoTuan_{r.WeekStart:yyyyMMdd}_tao{clock.ToLocal(r.GeneratedAtUtc):yyyyMMdd-HHmmss}.xlsx");

        using var wb = new XLWorkbook();

        var ws = wb.Worksheets.Add("Tổng quan");
        ws.Cell(1, 1).Value = $"Báo cáo tuần {r.WeekStart:dd/MM/yyyy} – {r.WeekEnd:dd/MM/yyyy}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        var rows = new (string, XLCellValue)[]
        {
            ("Người dùng", r.Owner.FullName),
            ("Ngày lập", clock.ToLocal(r.GeneratedAtUtc).ToString("dd/MM/yyyy HH:mm")),
            ("Dữ liệu CRM lúc", r.DataAsOfUtc is { } a ? clock.ToLocal(a).ToString("dd/MM/yyyy HH:mm") : "chưa đồng bộ"),
            ("Việc đang mở", r.Stats.Open),
            ("  Đang làm", r.Stats.InProgress),
            ("  Chưa bắt đầu", r.Stats.NotStarted),
            ("Quá hạn", r.Stats.Overdue),
            ("Đến hạn trong tuần", r.Stats.DueThisWeek),
            ("Hoàn thành trong tuần", r.Stats.CompletedThisWeek),
            ("Tỉ lệ đúng hạn (tuần, %)", r.Stats.OnTimeRateThisWeekPercent),
            ("Yêu cầu chờ xử lý", r.Approvals is null ? "không lấy" : r.Approvals.Error is null ? r.Approvals.Total : "lỗi đọc CRM"),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            ws.Cell(3 + i, 1).Value = rows[i].Item1;
            ws.Cell(3 + i, 2).Value = rows[i].Item2;
        }
        ws.Columns().AdjustToContents();

        AddTasks(wb, "Quá hạn", r.Overdue);
        AddTasks(wb, "Hoàn thành tuần này", r.CompletedThisWeek);
        AddTasks(wb, "Đến hạn tới tuần sau", r.UpcomingNextWeek);

        var pws = wb.Worksheets.Add("Dự án");
        Header(pws, "Mã", "Tên dự án", "Khách hàng", "Tiến độ (%)", "Tình trạng", "Hạn kết thúc", "Việc mở", "Việc trễ", "Leader");
        var row = 2;
        foreach (var p in r.Projects)
        {
            pws.Cell(row, 1).Value = p.Code;
            pws.Cell(row, 2).Value = p.Name;
            pws.Cell(row, 3).Value = p.CustomerName;
            pws.Cell(row, 4).Value = p.ProgressPercent;
            pws.Cell(row, 5).Value = p.ScheduleHealth;
            if (p.PlannedEnd is { } e) pws.Cell(row, 6).Value = e.ToDateTime(TimeOnly.MinValue);
            pws.Cell(row, 7).Value = p.OpenTasks;
            pws.Cell(row, 8).Value = p.OverdueTasks;
            pws.Cell(row, 9).Value = p.IsLeader ? "x" : "";
            row++;
        }
        Finish(pws, row - 1, 6);

        if (r.Approvals is { Error: null } ap)
        {
            var aws = wb.Worksheets.Add("Chờ xử lý");
            Header(aws, "Loại", "Mã", "Tiêu đề", "Bước", "Người đề nghị", "Chờ từ");
            row = 2;
            foreach (var x in ap.Items)
            {
                aws.Cell(row, 1).Value = x.TargetType;
                aws.Cell(row, 2).Value = x.TargetRef;
                aws.Cell(row, 3).Value = x.Title;
                aws.Cell(row, 4).Value = x.StepName;
                aws.Cell(row, 5).Value = x.RequestedBy;
                if (x.WaitingSinceUtc is { } w) aws.Cell(row, 6).Value = clock.ToLocal(w);
                row++;
            }
            Finish(aws, row - 1, 6, "dd/MM/yyyy HH:mm");
        }

        wb.SaveAs(path);
        return Task.FromResult(path);
    }

    private static void AddTasks(XLWorkbook wb, string name, IReadOnlyList<ReportTask> tasks)
    {
        var ws = wb.Worksheets.Add(name);
        Header(ws, "Dự án", "Tên dự án", "Mã WBS", "Công việc", "Trạng thái", "Hạn", "Hoàn thành ngày", "Tiến độ (%)", "Số ngày trễ");
        var row = 2;
        foreach (var t in tasks)
        {
            ws.Cell(row, 1).Value = t.ProjectCode;
            ws.Cell(row, 2).Value = t.ProjectName;
            ws.Cell(row, 3).Value = t.WbsCode;
            ws.Cell(row, 4).Value = t.Name;
            ws.Cell(row, 5).Value = t.Status;
            if (t.PlannedEnd is { } p) ws.Cell(row, 6).Value = p.ToDateTime(TimeOnly.MinValue);
            if (t.ActualEnd is { } a) ws.Cell(row, 7).Value = a.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 8).Value = t.ProgressPercent;
            ws.Cell(row, 9).Value = t.DaysLate;
            row++;
        }
        Finish(ws, row - 1, 6);
        ws.Column(7).Style.DateFormat.Format = "dd/MM/yyyy";
    }

    private static void Header(IXLWorksheet ws, params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++) ws.Cell(1, i + 1).Value = titles[i];
        var header = ws.Range(1, 1, 1, titles.Length);
        header.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E6F8EF"));
        ws.SheetView.FreezeRows(1);
    }

    private static void Finish(IXLWorksheet ws, int lastRow, int dateColumn, string format = "dd/MM/yyyy")
    {
        ws.Column(dateColumn).Style.DateFormat.Format = format;
        if (lastRow >= 1) ws.Range(1, 1, Math.Max(lastRow, 1), ws.LastColumnUsed()?.ColumnNumber() ?? 1).SetAutoFilter();
        ws.Columns().AdjustToContents(1, Math.Max(lastRow, 1));
    }
}
