using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Sync;
using WorkPlatform.Application.Workflows;
using WorkPlatform.Domain.Messaging;
using WorkPlatform.Domain.Workflows;
using WorkPlatform.FakeCrm;
using WorkPlatform.Infrastructure.Persistence;

namespace WorkPlatform.Tests;

public class WorkflowTests
{
    /// <summary>Đồng hồ chỉnh được: ngày hôm nay (giờ VN) + giờ chọn trước.</summary>
    private sealed class SettableTime(TimeOnly local) : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = At(local);
        public static DateTimeOffset At(TimeOnly local) =>
            new DateTimeOffset(DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)).ToDateTime(local), TimeSpan.FromHours(7)).ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => Utc;
    }

    private static readonly string[] AllDays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    private static async Task<(TestHost Host, SettableTime Time)> HostAsync(TimeOnly local, string owner = "dev1",
        bool link = true, Dictionary<string, string?>? extra = null)
    {
        var time = new SettableTime(local);
        var settings = new Dictionary<string, string?> { ["Owner:CrmUserName"] = owner };
        // Mọi ngày trong tuần để test không phụ thuộc hôm nay là thứ mấy.
        foreach (var wf in new[] { "MorningDigest", "DueSoon", "ApprovalReminder", "WeeklyReport" })
            for (var i = 0; i < AllDays.Length; i++) settings[$"Workflows:{wf}:Days:{i}"] = AllDays[i];
        foreach (var kv in extra ?? []) settings[kv.Key] = kv.Value;

        var host = await TestHost.StartAsync(extra: settings, configure: s => s.AddSingleton<TimeProvider>(time));
        await SyncAsync(host);
        if (link)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            db.ChannelBindings.Add(new ChannelBinding { Channel = NotificationService.ZaloBotChannel, ChatId = "chat-owner-0001", VerifiedAtUtc = time.Utc });
            await db.SaveChangesAsync();
        }
        return (host, time);
    }

    private static async Task SyncAsync(TestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<CrmSyncService>();
        await sync.SyncDirectoryAsync(default);
        await sync.SyncProjectsAsync(default);
    }

    private static async Task<IReadOnlyList<WorkflowExecution>> RunDueAsync(TestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunDueAsync(default);
    }

    private static async Task<List<Domain.Notifications.Notification>> NotificationsAsync(TestHost host, string category)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Notifications.AsNoTracking()
            .Where(n => n.Category == category).OrderBy(n => n.CreatedAtUtc).ToListAsync();
    }

    [Fact]
    public void Due_slots_respect_catch_up_window_and_days()
    {
        var s = new ScheduleOptions { Times = ["07:45", "14:00"], Days = ["Mon", "Wed"] };
        var wednesday = new DateTime(2026, 12, 9, 9, 0, 0); // thứ Tư
        Assert.Equal([new DateTime(2026, 12, 9, 7, 45, 0)], s.DueSlots(wednesday, TimeSpan.FromHours(2)));
        Assert.Empty(s.DueSlots(wednesday.AddHours(2), TimeSpan.FromHours(2))); // 07:45 đã quá cửa sổ chạy bù
        Assert.Empty(s.DueSlots(new DateTime(2026, 12, 10, 8, 0, 0), TimeSpan.FromHours(2))); // thứ Năm không có lịch
        // Qua nửa đêm: cửa sổ bắt đầu từ hôm trước.
        var late = new ScheduleOptions { Times = ["23:30"], Days = AllDays };
        Assert.Single(late.DueSlots(new DateTime(2026, 12, 10, 0, 30, 0), TimeSpan.FromHours(2)));
        Assert.Equal("07:45, 14:00 (T2, T4)", s.Describe());
    }

    [Fact]
    public void Configured_days_replace_defaults_instead_of_being_appended()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Workflows:WeeklyReport:Days:0"] = "Thu",
            ["Workflows:MorningDigest:Times:0"] = "06:30",
        }).Build();
        var services = new ServiceCollection().AddOptions<WorkflowOptions>().Bind(config.GetSection("Workflows"))
            .PostConfigure(o => o.ApplyDefaults()).Services.BuildServiceProvider();
        var o = services.GetRequiredService<IOptions<WorkflowOptions>>().Value;
        Assert.Equal(["Thu"], o.WeeklyReport.Days);
        Assert.Equal(["17:00"], o.WeeklyReport.Times);
        Assert.Equal(["06:30"], o.MorningDigest.Times);
        Assert.Equal(6, o.MorningDigest.Days.Length);
        Assert.True(o.SchedulesAreValid());
        o.DueSoon.Times = ["8h"];
        Assert.False(o.SchedulesAreValid());
    }

    [Fact]
    public async Task Morning_digest_runs_once_per_slot_and_is_idempotent()
    {
        var (host, time) = await HostAsync(new TimeOnly(7, 50));
        await using var _ = host;

        var first = await RunDueAsync(host);
        var digest = Assert.Single(first, e => e.WorkflowKey == "morning-digest");
        Assert.Equal(WorkflowExecutionStatus.Succeeded, digest.Status);
        var sent = Assert.Single(await NotificationsAsync(host, "workflow:morning-digest"));
        Assert.Contains("Quá hạn: 6", sent.Text);
        Assert.Contains("[DA-2026-006] 01.2 Thiết kế giải pháp", sent.Text);

        time.Utc = time.Utc.AddMinutes(5);
        Assert.DoesNotContain(await RunDueAsync(host), e => e.WorkflowKey == "morning-digest");
        Assert.Single(await NotificationsAsync(host, "workflow:morning-digest"));
    }

    [Fact]
    public async Task Scheduled_workflow_waits_for_fresh_sync_and_skips_slots_outside_catch_up()
    {
        var (host, time) = await HostAsync(new TimeOnly(7, 50));
        await using var _ = host;

        // Dữ liệu cũ hơn 60 phút: không chạy, chờ đồng bộ.
        time.Utc = time.Utc.AddMinutes(90); // 09:20
        var waiting = await RunDueAsync(host);
        Assert.DoesNotContain(waiting, e => e.WorkflowKey is "morning-digest" or "due-soon");
        Assert.Contains(waiting, e => e.WorkflowKey == "approval-reminder"); // đọc trực tiếp CRM, không cần cache

        await SyncAsync(host);
        var caughtUp = await RunDueAsync(host);
        Assert.Contains(caughtUp, e => e.WorkflowKey == "morning-digest" && e.TriggerRef.EndsWith("T07:45"));
        Assert.Contains(caughtUp, e => e.WorkflowKey == "due-soon");

        // 11:00: mốc 08:00 đã ngoài cửa sổ 120 phút ⇒ không có lần chạy mới nào cho due-soon.
        time.Utc = SettableTime.At(new TimeOnly(11, 0));
        await SyncAsync(host);
        Assert.DoesNotContain(await RunDueAsync(host), e => e.WorkflowKey == "due-soon");
    }

    [Fact]
    public async Task Approval_reminder_lists_only_stale_requests_without_approving()
    {
        var (host, _) = await HostAsync(new TimeOnly(9, 5));
        await using var __ = host;

        await RunDueAsync(host);
        var n = Assert.Single(await NotificationsAsync(host, "workflow:approval-reminder"));
        Assert.Contains("1 yêu cầu đã chờ bạn xử lý hơn 24 giờ", n.Text);
        Assert.Contains("NP-2026-0412", n.Text);
        Assert.DoesNotContain("BC-2026-W49", n.Text); // mới chờ 5 giờ
        Assert.Contains("bot không duyệt thay", n.Text);
    }

    [Fact]
    public async Task Weekly_report_sends_summary_and_saves_excel()
    {
        var (host, _) = await HostAsync(new TimeOnly(17, 10));
        await using var __ = host;

        var runs = await RunDueAsync(host);
        Assert.Contains(runs, e => e.WorkflowKey == "weekly-report" && e.Status == WorkflowExecutionStatus.Succeeded);
        var n = await NotificationsAsync(host, "workflow:weekly-report");
        var text = string.Concat(n.Select(x => x.Text));
        Assert.Contains("Báo cáo tuần", text);
        var path = text[(text.LastIndexOf(": ", StringComparison.Ordinal) + 2)..].Trim();
        Assert.True(File.Exists(path), path);
    }

    [Fact]
    public async Task Without_zalo_link_scheduled_workflows_skip_instead_of_queueing()
    {
        var (host, _) = await HostAsync(new TimeOnly(7, 50), link: false);
        await using var __ = host;

        var digest = Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "morning-digest");
        Assert.Equal(WorkflowExecutionStatus.Skipped, digest.Status);
        Assert.Empty(await NotificationsAsync(host, "workflow:morning-digest"));
    }

    [Fact]
    public async Task Crm_changes_first_run_is_baseline_then_reports_new_items_once()
    {
        var (host, time) = await HostAsync(new TimeOnly(12, 0));
        await using var _ = host;

        var baseline = Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "crm-changes");
        Assert.Equal(WorkflowExecutionStatus.Skipped, baseline.Status);
        Assert.Empty(await NotificationsAsync(host, "workflow:crm-changes"));

        // Thay đổi trên CRM: việc mới giao cho dev1, dự án 4 chuyển Late, có yêu cầu duyệt mới.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var data = host.CrmData;
        lock (data.Gate)
        {
            var p4 = data.Projects.Single(p => p.Code == "DA-2026-004");
            p4.ScheduleHealth = "Late";
            p4.WbsNodes.Add(new FakeWbsNode(FakeCrmData.G("new", 1), p4.WbsNodes[0].Id, "01.5", "Viết tài liệu vận hành", "Task", 5,
                FakeCrmData.G("u", 3), [FakeCrmData.G("u", 3)], "NotStarted", today, today.AddDays(5)));
            data.Approvals.Add(new FakeApproval(FakeCrmData.G("a", 9), "OperationalRequest", "DX-2026-0099", "Đề xuất mua thiết bị",
                "Trưởng bộ phận duyệt", "Hoàng Văn Bán", DateTimeOffset.UtcNow.AddMinutes(-10)));
        }
        time.Utc = time.Utc.AddMinutes(15);
        await SyncAsync(host);

        var changes = Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "crm-changes");
        Assert.Equal(WorkflowExecutionStatus.Succeeded, changes.Status);
        var text = Assert.Single(await NotificationsAsync(host, "workflow:crm-changes")).Text;
        Assert.Contains("Việc mới giao cho bạn: 1", text);
        Assert.Contains("01.5 Viết tài liệu vận hành", text);
        Assert.Contains("DA-2026-004", text);
        Assert.Contains("Green → 🔴 Red", text);
        Assert.Contains("DX-2026-0099", text);
        Assert.DoesNotContain("Việc vừa quá hạn", text); // 6 việc quá hạn đã có từ baseline

        // Lượt đồng bộ sau không có gì mới ⇒ không gửi thêm.
        time.Utc = time.Utc.AddMinutes(15);
        await SyncAsync(host);
        var quiet = Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "crm-changes");
        Assert.Equal(WorkflowExecutionStatus.Skipped, quiet.Status);
        Assert.Single(await NotificationsAsync(host, "workflow:crm-changes"));
    }

    [Fact]
    public async Task Crm_changes_alerts_leader_about_team_tasks_late_three_days()
    {
        var (host, time) = await HostAsync(new TimeOnly(12, 0), owner: "leader");
        await using var _ = host;
        await RunDueAsync(host); // baseline: các việc của dev1 trễ ≥3 ngày (dự án 3–6) đã có sẵn

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        lock (host.CrmData.Gate)
        {
            var p1 = host.CrmData.Projects.Single(p => p.Code == "DA-2026-001");
            p1.WbsNodes.Add(new FakeWbsNode(FakeCrmData.G("late", 1), p1.WbsNodes[0].Id, "01.6", "Lắp đặt tại xưởng", "Task", 6,
                FakeCrmData.G("u", 4), [FakeCrmData.G("u", 4)], "InProgress", today.AddDays(-10), today.AddDays(-4)));
        }
        time.Utc = time.Utc.AddMinutes(15);
        await SyncAsync(host);
        await RunDueAsync(host);

        var text = Assert.Single(await NotificationsAsync(host, "workflow:crm-changes")).Text;
        Assert.Contains("dự án bạn làm leader trễ từ 3 ngày: 1", text);
        Assert.Contains("01.6 Lắp đặt tại xưởng – hạn", text);
        Assert.Contains("Phạm Thị Hai", text);
    }

    [Fact]
    public async Task Failed_run_is_retried_then_gives_up_after_max_attempts()
    {
        var (host, time) = await HostAsync(new TimeOnly(9, 5));
        await using var _ = host;
        host.CrmData.FailApprovals = true;

        var exec = Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "approval-reminder");
        Assert.Equal(WorkflowExecutionStatus.Failed, exec.Status);
        Assert.Contains("hộp phê duyệt", exec.Error);

        Assert.DoesNotContain(await RunDueAsync(host), e => e.WorkflowKey == "approval-reminder"); // chưa tới giờ thử lại
        time.Utc = time.Utc.AddMinutes(6);
        Assert.Equal(2, Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "approval-reminder").Attempts);
        time.Utc = time.Utc.AddMinutes(11);
        Assert.Equal(3, Assert.Single(await RunDueAsync(host), e => e.WorkflowKey == "approval-reminder").Attempts);
        time.Utc = time.Utc.AddMinutes(30);
        Assert.DoesNotContain(await RunDueAsync(host), e => e.WorkflowKey == "approval-reminder"); // hết 3 lượt
    }

    [Fact]
    public async Task Manual_run_and_status_command()
    {
        var (host, _) = await HostAsync(new TimeOnly(15, 0), owner: "dev2"); // dev2 là PIC việc 01.3 hạn sau 2 ngày
        await using var __ = host;

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var exec = await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunManualAsync("due-soon", default);
            Assert.Equal(WorkflowExecutionStatus.Succeeded, exec.Status);
            Assert.StartsWith("manual:", exec.TriggerRef);
        }
        Assert.Contains("01.3 Lập trình & kiểm thử", (await NotificationsAsync(host, "workflow:due-soon"))[0].Text);

        await using var s2 = host.Services.CreateAsyncScope();
        var text = await s2.ServiceProvider.GetRequiredService<CommandHandler>().HandleAsync("/tudong", [], default);
        Assert.Contains("Nhắc việc buổi sáng – 07:45 (hằng ngày)", text);
        Assert.Contains("Cảnh báo sắp đến hạn", text);
        Assert.Contains("đã gửi", text);
        Assert.Contains("sau mỗi lần đồng bộ dự án", text);
    }
}
