using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Reports;
using WorkPlatform.Application.Sync;

namespace WorkPlatform.Tests;

public class Phase8Tests
{
    private static async Task<TestHost> SyncedHostAsync(string apiKey = "local-dev-key")
    {
        var host = await TestHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<CrmSyncService>();
        await sync.SyncDirectoryAsync(default);
        await sync.SyncProjectsAsync(default);
        return host;
    }

    private static async Task<string> Command(TestHost host, string command, params string[] args)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommandHandler>().HandleAsync(command, args, default);
    }

    [Fact]
    public async Task Pending_approvals_are_read_live_and_ordered_oldest_first()
    {
        await using var host = await SyncedHostAsync();
        await using var scope = host.Services.CreateAsyncScope();

        var r = await scope.ServiceProvider.GetRequiredService<ApprovalQueries>().GetPendingAsync(default);

        Assert.Null(r.Error);
        Assert.Equal(2, r.Total);
        Assert.Equal("NP-2026-0412", r.Items[0].TargetRef);
        Assert.Equal("Trưởng bộ phận duyệt", r.Items[0].StepName);
        Assert.Equal(1, r.CountsByType["ProjectReport"]);

        var text = await Command(host, "/choduyet");
        Assert.Contains("Yêu cầu chờ bạn xử lý: 2", text);
        Assert.Contains("[Đơn từ] NP-2026-0412", text);
        Assert.Contains("bot không thực hiện thao tác duyệt", text);
    }

    [Fact]
    public async Task Approval_error_is_reported_not_thrown()
    {
        await using var host = await TestHost.StartAsync(apiKey: "wrong");
        await using var scope = host.Services.CreateAsyncScope();

        var r = await scope.ServiceProvider.GetRequiredService<ApprovalQueries>().GetPendingAsync(default);

        Assert.NotNull(r.Error);
        Assert.Empty(r.Items);
    }

    [Fact]
    public async Task Project_commands_list_my_projects_and_show_status_with_portfolio_health()
    {
        await using var host = await SyncedHostAsync();

        var list = await Command(host, "/duan");
        Assert.Contains("Dự án bạn tham gia (đang chạy): 6", list);
        Assert.DoesNotContain("DA-2026-007", list); // dự án đã kết thúc

        var detail = await Command(host, "/duan", "DA-2026-002");
        Assert.Contains("📁 DA-2026-002", detail);
        Assert.Contains("Sức khỏe tổng: 🔴 Red", detail);
        Assert.Contains("Vấn đề đang mở: 2", detail);
        Assert.Contains("quá hạn 1", detail);

        var ambiguous = await Command(host, "/duan", "mẫu");
        Assert.Contains("dự án khớp", ambiguous);

        Assert.Contains("Không tìm thấy", await Command(host, "/duan", "khong-ton-tai"));
    }

    [Fact]
    public async Task Statistics_count_open_overdue_and_completed_this_week()
    {
        await using var host = await SyncedHostAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var owner = (await scope.ServiceProvider.GetRequiredService<OwnerResolver>().GetAsync(default))!;
        var today = scope.ServiceProvider.GetRequiredService<LocalClock>().Today;

        var s = await scope.ServiceProvider.GetRequiredService<ReportService>().GetStatisticsAsync(owner.CrmUserId, today, default);

        Assert.Equal(6, s.Open);
        Assert.Equal(6, s.InProgress);
        Assert.Equal(6, s.Overdue);
        Assert.Equal(1, s.CompletedThisWeek); // DA-2026-001 / 01.1 hoàn thành hôm nay
        Assert.Equal(0, s.OnTimeRateThisWeekPercent); // hoàn thành trễ hạn
        Assert.Contains("Hoàn thành tuần này: 1", await Command(host, "/thongke"));
    }

    [Fact]
    public async Task Weekly_report_text_and_excel_export()
    {
        await using var host = await SyncedHostAsync();

        var text = await Command(host, "/baocao");
        Assert.Contains("Báo cáo tuần", text);
        Assert.Contains("Lê Văn Một", text);
        Assert.Contains("Đã hoàn thành tuần này: 1", text);
        Assert.Contains("Chờ bạn xử lý: 2 yêu cầu", text);

        var withExcel = await Command(host, "/baocao", "excel");
        var path = withExcel[(withExcel.IndexOf("máy tính: ", StringComparison.Ordinal) + "máy tính: ".Length)..].Trim();
        Assert.True(File.Exists(path), path);
        using var wb = new XLWorkbook(path);
        Assert.Equal(["Tổng quan", "Quá hạn", "Hoàn thành tuần này", "Đến hạn tới tuần sau", "Dự án", "Chờ xử lý"],
            wb.Worksheets.Select(w => w.Name));
        Assert.Equal(6, wb.Worksheet("Quá hạn").LastRowUsed()!.RowNumber() - 1);
        Assert.Equal(6, wb.Worksheet("Dự án").LastRowUsed()!.RowNumber() - 1);
        Assert.Equal(2, wb.Worksheet("Chờ xử lý").LastRowUsed()!.RowNumber() - 1);
    }

    [Fact]
    public void Week_starts_on_monday()
    {
        Assert.Equal(new DateOnly(2026, 12, 7), LocalClock.WeekStart(new DateOnly(2026, 12, 9)));  // thứ Tư
        Assert.Equal(new DateOnly(2026, 12, 7), LocalClock.WeekStart(new DateOnly(2026, 12, 13))); // Chủ nhật
        Assert.Equal(new DateOnly(2026, 12, 14), LocalClock.WeekStart(new DateOnly(2026, 12, 14))); // thứ Hai
    }
}
