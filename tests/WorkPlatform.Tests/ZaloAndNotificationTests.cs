using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Sync;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Domain.Messaging;
using WorkPlatform.Domain.Notifications;
using WorkPlatform.FakeZalo;
using WorkPlatform.Infrastructure.Persistence;

namespace WorkPlatform.Tests;

public class ZaloAndNotificationTests
{
    private static async Task<T> Scoped<T>(TestHost host, Func<IServiceProvider, Task<T>> f)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await f(scope.ServiceProvider);
    }

    /// <summary>Mô phỏng một vòng: lấy 1 tin từ Zalo giả → xử lý → gửi outbox.</summary>
    private static async Task PumpAsync(TestHost host)
    {
        var zalo = host.Services.GetRequiredService<IZaloBotClient>();
        while (await zalo.GetUpdateAsync(1, default) is { } update)
            await Scoped(host, sp => sp.GetRequiredService<IncomingMessageProcessor>().ProcessAsync(update, default));
        await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));
    }

    private static async Task<string> LinkOwnerAsync(TestHost host)
    {
        var code = await Scoped(host, sp => sp.GetRequiredService<LinkingService>().CreateCodeAsync(NotificationService.ZaloBotChannel, default));
        host.Zalo.UserSends($"/lienket {code}");
        await PumpAsync(host);
        return code;
    }

    [Fact]
    public async Task Client_getMe_and_408_means_no_update()
    {
        await using var host = await TestHost.StartAsync();
        var zalo = host.Services.GetRequiredService<IZaloBotClient>();

        var me = await zalo.GetMeAsync(default);
        var none = await zalo.GetUpdateAsync(1, default);

        Assert.Equal("123456", me.Id);
        Assert.Null(none);
    }

    [Fact]
    public async Task Wrong_token_is_permanent_error_without_token_in_message()
    {
        await using var host = await TestHost.StartAsync(extra: new() { ["Zalo:BotToken"] = "999:secret-should-not-leak" });
        var zalo = host.Services.GetRequiredService<IZaloBotClient>();

        var ex = await Assert.ThrowsAsync<ZaloApiException>(() => zalo.GetMeAsync(default));

        Assert.Equal(401, ex.ErrorCode);
        Assert.False(ex.IsTransient);
        Assert.DoesNotContain("secret-should-not-leak", ex.Message);
    }

    [Fact]
    public async Task Link_with_code_then_commands_return_owner_tasks()
    {
        await using var host = await TestHost.StartAsync();
        await Scoped(host, sp => sp.GetRequiredService<CrmSyncService>().SyncDirectoryAsync(default));
        await Scoped(host, sp => sp.GetRequiredService<CrmSyncService>().SyncProjectsAsync(default));

        await LinkOwnerAsync(host);
        Assert.Contains("Đã liên kết", host.Zalo.Sent.Last().Text);

        host.Zalo.UserSends("/quahan");
        await PumpAsync(host);
        var reply = host.Zalo.Sent.Last();
        Assert.Equal(FakeZaloState.OwnerChatId, reply.ChatId);
        Assert.Contains("Việc quá hạn: 6", reply.Text); // dev1 là PIC "Thiết kế giải pháp" ở 6 dự án đang chạy
        Assert.Contains("trễ 6 ngày", reply.Text);

        host.Zalo.UserSends("/sapden 7");
        await PumpAsync(host);
        Assert.Contains("Việc đến hạn trong 7 ngày tới: 0", host.Zalo.Sent.Last().Text); // việc sắp đến hạn của dev2, không phải dev1

        host.Zalo.UserSends("/trangthai");
        await PumpAsync(host);
        Assert.Contains("Dự án đang chạy: 6/7", host.Zalo.Sent.Last().Text);
    }

    [Fact]
    public async Task Wrong_code_is_rejected_and_locked_after_five_attempts()
    {
        await using var host = await TestHost.StartAsync();
        var code = await Scoped(host, sp => sp.GetRequiredService<LinkingService>().CreateCodeAsync(NotificationService.ZaloBotChannel, default));
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++) host.Zalo.UserSends($"/lienket {wrong}");
        host.Zalo.UserSends($"/lienket {code}"); // mã đúng nhưng đã bị khóa
        await PumpAsync(host);

        Assert.Null(await Scoped(host, sp => sp.GetRequiredService<LinkingService>().GetActiveBindingAsync(NotificationService.ZaloBotChannel, default)));
        Assert.Contains("Mã không đúng", host.Zalo.Sent.Last().Text);
    }

    [Fact]
    public async Task Stranger_gets_no_data_after_owner_is_linked()
    {
        await using var host = await TestHost.StartAsync();
        await Scoped(host, sp => sp.GetRequiredService<CrmSyncService>().SyncProjectsAsync(default));
        await LinkOwnerAsync(host);
        var sentBefore = host.Zalo.Sent.Count;

        host.Zalo.UserSends("/quahan", FakeZaloState.StrangerChatId, "Người lạ");
        await PumpAsync(host);

        Assert.Equal(sentBefore, host.Zalo.Sent.Count); // không trả lời gì
        var inbound = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().InboundMessages
            .SingleAsync(m => m.ChatId == FakeZaloState.StrangerChatId));
        Assert.Equal(InboundStatus.Ignored, inbound.Status);
    }

    [Fact]
    public async Task Duplicate_message_id_is_processed_once()
    {
        await using var host = await TestHost.StartAsync();
        await LinkOwnerAsync(host);
        var before = host.Zalo.Sent.Count;

        host.Zalo.UserSends("/trogiup", messageId: "dup-1");
        host.Zalo.UserSends("/trogiup", messageId: "dup-1");
        await PumpAsync(host);

        Assert.Equal(before + 1, host.Zalo.Sent.Count);
    }

    [Fact]
    public async Task Enqueue_is_idempotent_and_long_text_is_split()
    {
        await using var host = await TestHost.StartAsync();
        var longText = string.Join("\n", Enumerable.Range(1, 300).Select(i => $"Dòng số {i} của báo cáo"));

        var first = await Scoped(host, sp => sp.GetRequiredService<INotificationService>()
            .EnqueueAsync(new NotificationRequest("report:2026-W50", "report", longText), default));
        var second = await Scoped(host, sp => sp.GetRequiredService<INotificationService>()
            .EnqueueAsync(new NotificationRequest("report:2026-W50", "report", longText), default));

        Assert.True(first.Count >= 3);
        Assert.Equal(first, second);
        var texts = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.Select(n => n.Text).ToListAsync());
        Assert.All(texts, t => Assert.True(t.Length <= 2000));
    }

    [Fact]
    public async Task Transient_send_failure_is_retried_then_sent()
    {
        await using var host = await TestHost.StartAsync();
        await LinkOwnerAsync(host);
        host.Zalo.FailNextSends = 1;
        host.Zalo.FailSendCode = 503;
        var ids = await Scoped(host, sp => sp.GetRequiredService<INotificationService>()
            .EnqueueAsync(new NotificationRequest("t:1", "work", "Xin chào", NotificationPriority.High), default));

        await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));
        var afterFirst = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.AsNoTracking().SingleAsync(n => n.Id == ids[0]));
        Assert.Equal(NotificationStatus.RetryWaiting, afterFirst.Status);

        // Cho tới hạn thử lại
        await Scoped(host, async sp =>
        {
            var db = sp.GetRequiredService<PlatformDbContext>();
            var n = await db.Notifications.SingleAsync(x => x.Id == ids[0]);
            n.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
            return await db.SaveChangesAsync();
        });
        await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));

        var final = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.Include(n => n.Attempts).AsNoTracking().SingleAsync(n => n.Id == ids[0]));
        Assert.Equal(NotificationStatus.Sent, final.Status);
        Assert.Equal(2, final.Attempts.Count);
        Assert.Equal("Xin chào", host.Zalo.Sent.Last().Text);
    }

    [Fact]
    public async Task Permanent_failure_and_no_binding_and_dry_run()
    {
        // Chưa liên kết ⇒ không gửi (Suppressed)
        await using (var host = await TestHost.StartAsync())
        {
            await Scoped(host, sp => sp.GetRequiredService<INotificationService>().EnqueueAsync(new NotificationRequest("x:1", "work", "A"), default));
            await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));
            var n = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.SingleAsync());
            Assert.Equal(NotificationStatus.Suppressed, n.Status);
            Assert.Empty(host.Zalo.Sent);
        }

        // Lỗi 400 ⇒ Failed, không thử lại
        await using (var host = await TestHost.StartAsync())
        {
            await LinkOwnerAsync(host);
            host.Zalo.FailNextSends = 1; host.Zalo.FailSendCode = 400;
            await Scoped(host, sp => sp.GetRequiredService<INotificationService>().EnqueueAsync(new NotificationRequest("x:2", "work", "B"), default));
            await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));
            var n = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.SingleAsync(x => x.IdempotencyKey == "x:2"));
            Assert.Equal(NotificationStatus.Failed, n.Status);
        }

        // Dry-run ⇒ không gọi Zalo
        await using (var host = await TestHost.StartAsync(extra: new() { ["Notifications:DryRun"] = "true" }))
        {
            await LinkOwnerAsync(host);
            var sent = host.Zalo.Sent.Count;
            await Scoped(host, sp => sp.GetRequiredService<INotificationService>().EnqueueAsync(new NotificationRequest("x:3", "work", "C"), default));
            await Scoped(host, sp => sp.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(default));
            var n = await Scoped(host, sp => sp.GetRequiredService<PlatformDbContext>().Notifications.SingleAsync(x => x.IdempotencyKey == "x:3"));
            Assert.Equal(NotificationStatus.DryRun, n.Status);
            Assert.Equal(sent, host.Zalo.Sent.Count);
        }
    }

    [Theory]
    [InlineData("2026-12-09T15:00:00Z", "2026-12-10T00:00:00Z")] // 22:00 VN ⇒ dời tới 07:00 VN hôm sau
    [InlineData("2026-12-09T23:30:00Z", "2026-12-10T00:00:00Z")] // 06:30 VN ⇒ 07:00 VN
    [InlineData("2026-12-09T03:00:00Z", null)]                    // 10:00 VN ⇒ không yên lặng
    public void Quiet_hours_are_computed_in_vietnam_time(string nowUtc, string? expectedUtc)
    {
        var dispatcher = new NotificationDispatcher(null!, null!, TimeProvider.System,
            Options.Create(new NotificationOptions()), NullLogger<NotificationDispatcher>.Instance);

        var until = dispatcher.QuietUntil(DateTimeOffset.Parse(nowUtc));

        Assert.Equal(expectedUtc is null ? null : DateTimeOffset.Parse(expectedUtc), until);
    }

    [Fact]
    public void Text_chunker_respects_limit()
    {
        var parts = TextChunker.Split(new string('a', 4500), 2000);
        Assert.Equal([2000, 2000, 500], parts.Select(p => p.Length));
    }
}
