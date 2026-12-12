using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Meals;
using WorkPlatform.Infrastructure.Persistence;
using WorkPlatform.Mcp;

namespace WorkPlatform.Tests;

public class MealTests
{
    /// <summary>Giờ cố định theo giờ Việt Nam của NGÀY HÔM NAY (CRM giả cũng lấy "hôm nay" theo UTC+7).</summary>
    private sealed class FixedLocalTime(TimeOnly local) : TimeProvider
    {
        private readonly DateTimeOffset _utc = new DateTimeOffset(
            DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)).ToDateTime(local), TimeSpan.FromHours(7)).ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utc;
    }

    private static Task<TestHost> HostAt(TimeOnly local, Dictionary<string, string?>? extra = null, string apiKey = "local-dev-key") =>
        TestHost.StartAsync(apiKey: apiKey, extra: extra, configure: s => s.AddSingleton<TimeProvider>(new FixedLocalTime(local)));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

    private static async Task<string> Command(TestHost host, params string[] parts)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommandHandler>().HandleAsync(parts[0], parts[1..], default);
    }

    [Fact]
    public async Task Day_info_combines_menu_image_and_my_registration()
    {
        await using var host = await HostAt(new TimeOnly(8, 30));
        await using var scope = host.Services.CreateAsyncScope();
        var meals = scope.ServiceProvider.GetRequiredService<MealQueries>();

        var today = await meals.GetDayAsync(Today, default);
        Assert.Null(today.MenuError);
        Assert.Null(today.RegistrationError);
        Assert.True(today.IsMealDay);
        Assert.True(today.HasMenuImage);
        Assert.NotNull(today.MenuUpdatedAtUtc);
        Assert.Equal(TimeSpan.Zero, today.MenuUpdatedAtUtc!.Value.Offset);
        Assert.Equal(new MealRegistration(true, 2, 1, 0, null), today.Registration);
        Assert.Equal("09:15", today.CutoffTime);

        var tomorrow = await meals.GetDayAsync(Today.AddDays(1), default);
        Assert.False(tomorrow.HasMenuImage);
        Assert.False(tomorrow.Registration!.IsRegistered);

        var holiday = await meals.GetDayAsync(Today.AddDays(2), default);
        Assert.False(holiday.IsMealDay);

        var image = await meals.GetImageAsync(Today, default);
        Assert.NotNull(image);
        Assert.Equal("image/png", image!.ContentType);
        Assert.Equal(0x89, image.Content[0]);
        Assert.Null(await meals.GetImageAsync(Today.AddDays(1), default)); // 404 ⇒ null
    }

    [Fact]
    public async Task Menu_command_saves_image_and_links_to_crm_page()
    {
        await using var host = await HostAt(new TimeOnly(8, 30));

        var text = await Command(host, "/thucdon");
        Assert.Contains("(hôm nay)", text);
        Assert.Contains("Thực đơn: đã có ảnh", text);
        Assert.Contains("✅ Bạn đã đăng ký: Thực đơn 2 (1 suất)", text);
        Assert.Contains("https://crm.nmi.vn/administration?view=meal-register", text);
        var path = text.Split('\n').Single(l => l.StartsWith("💾"))["💾 Ảnh đã lưu trên máy: ".Length..].Trim();
        Assert.True(File.Exists(path), path);
        Assert.EndsWith($"thucdon-{Today:yyyy-MM-dd}.png", path);

        var tomorrow = await Command(host, "/thucdon", "mai");
        Assert.Contains("(ngày mai)", tomorrow);
        Assert.Contains("CRM chưa có ảnh thực đơn", tomorrow);
        Assert.Contains("⚠️ Bạn chưa đăng ký. Hạn: trước 09:15", tomorrow);
        Assert.DoesNotContain("💾", tomorrow);

        Assert.Contains("Ngày nghỉ", await Command(host, "/thucdon", Today.AddDays(2).ToString("dd/MM/yyyy")));
        Assert.Contains("Không hiểu ngày", await Command(host, "/thucdon", "abc"));
        Assert.Contains("/thucdon", CommandHandler.Help);
    }

    [Fact]
    public async Task Crm_errors_are_reported_in_the_reply_not_thrown()
    {
        await using var host = await HostAt(new TimeOnly(8, 30), apiKey: "wrong");
        var text = await Command(host, "/thucdon");
        Assert.Contains("Thực đơn: không đọc được từ CRM", text);
        Assert.Contains("Đăng ký của bạn: không đọc được", text);
    }

    [Fact]
    public async Task Morning_reminder_is_sent_once_inside_the_window()
    {
        await using (var early = await HostAt(new TimeOnly(7, 30)))
        await using (var scope = early.Services.CreateAsyncScope())
            Assert.Equal(MealReminderOutcome.OutsideWindow,
                await scope.ServiceProvider.GetRequiredService<MealReminderService>().RunOnceAsync(default));

        await using (var late = await HostAt(new TimeOnly(9, 15)))
        await using (var scope = late.Services.CreateAsyncScope())
            Assert.Equal(MealReminderOutcome.OutsideWindow,
                await scope.ServiceProvider.GetRequiredService<MealReminderService>().RunOnceAsync(default));

        await using var host = await HostAt(new TimeOnly(8, 30));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var reminder = scope.ServiceProvider.GetRequiredService<MealReminderService>();
            Assert.Equal(MealReminderOutcome.Enqueued, await reminder.RunOnceAsync(default));
            Assert.Equal(MealReminderOutcome.AlreadySent, await reminder.RunOnceAsync(default));
        }
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var sent = await db.Notifications.Where(n => n.Category == MealReminderService.Category).ToListAsync();
            var n = Assert.Single(sent);
            Assert.Equal(MealReminderService.KeyFor(Today), n.IdempotencyKey);
            Assert.Contains("Bạn đã đăng ký: Thực đơn 2", n.Text);
            Assert.Contains("💾 Ảnh đã lưu trên máy", n.Text);
            Assert.Contains("view=meal-register", n.Text);
        }
    }

    [Fact]
    public async Task Reminder_waits_for_menu_and_can_skip_when_already_registered()
    {
        await using var host = await HostAt(new TimeOnly(8, 30));
        lock (host.CrmData.Gate) host.CrmData.MealMenuDates.Clear();
        await using (var scope = host.Services.CreateAsyncScope())
            Assert.Equal(MealReminderOutcome.MenuNotReady,
                await scope.ServiceProvider.GetRequiredService<MealReminderService>().RunOnceAsync(default));

        await using var skipHost = await HostAt(new TimeOnly(8, 30), new() { ["Meals:RemindOnlyWhenNotRegistered"] = "true" });
        await using (var scope = skipHost.Services.CreateAsyncScope())
            Assert.Equal(MealReminderOutcome.SkippedAlreadyRegistered,
                await scope.ServiceProvider.GetRequiredService<MealReminderService>().RunOnceAsync(default));
    }

    [Fact]
    public async Task Mcp_tool_returns_menu_image_for_claude_to_read()
    {
        await using var host = await HostAt(new TimeOnly(8, 30));
        await using var scope = host.Services.CreateAsyncScope();
        var tool = new MealTools(scope.ServiceProvider.GetRequiredService<MealQueries>(), scope.ServiceProvider.GetRequiredService<LocalClock>());

        var result = await tool.GetMealMenu(null, default);
        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(result.Content[0]);
        Assert.Contains("Người dùng đã đăng ký: Thực đơn 2", text.Text);
        var image = Assert.IsType<ImageContentBlock>(result.Content[1]);
        Assert.Equal("image/png", image.MimeType);

        var noMenu = await tool.GetMealMenu(Today.AddDays(1).ToString("yyyy-MM-dd"), default);
        Assert.Single(noMenu.Content);
        Assert.Contains("chưa có ảnh", ((TextContentBlock)noMenu.Content[0]).Text);

        Assert.True((await tool.GetMealMenu("15/12", default)).IsError);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("mai", 1)]
    public void Parse_relative_days(string arg, int offset)
    {
        var today = new DateOnly(2026, 12, 11);
        Assert.True(MealText.TryParseDay(arg.Length == 0 ? [] : [arg], today, out var d));
        Assert.Equal(today.AddDays(offset), d);
    }

    [Fact]
    public void Parse_explicit_dates()
    {
        var today = new DateOnly(2026, 12, 11);
        Assert.True(MealText.TryParseDay(["15/12"], today, out var a));
        Assert.Equal(new DateOnly(2026, 12, 15), a);
        Assert.True(MealText.TryParseDay(["2/1/2027"], today, out var b));
        Assert.Equal(new DateOnly(2027, 1, 2), b);
        Assert.False(MealText.TryParseDay(["32/12"], today, out _));
    }
}
