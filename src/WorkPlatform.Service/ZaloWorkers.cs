using Microsoft.Extensions.Options;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Infrastructure.Zalo;

namespace WorkPlatform.Service;

/// <summary>Nhận tin Zalo Bot bằng long polling (getUpdates) – không cần URL công khai.</summary>
public sealed class ZaloPollingWorker(
    IServiceScopeFactory scopes, IZaloBotClient zalo, IOptionsMonitor<ZaloOptions> options, ILogger<ZaloPollingWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.IsConfigured)
        {
            logger.LogWarning("Zalo Bot chưa cấu hình (Zalo:BotToken) hoặc đang tắt – không nhận tin Zalo.");
            return;
        }

        try
        {
            var me = await zalo.GetMeAsync(stoppingToken);
            logger.LogInformation("Đã kết nối Zalo Bot: {BotName}", me.AccountName ?? me.Id);
        }
        catch (ZaloApiException ex)
        {
            logger.LogError("Không kết nối được Zalo Bot: {Message}. Kiểm tra token.", ex.Message);
            if (ex.ErrorCode == 401) return;
        }

        await LinkCodeAnnouncer.AnnounceIfUnlinkedAsync(scopes, logger, stoppingToken);

        var delay = TimeSpan.FromSeconds(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var update = await zalo.GetUpdateAsync(options.CurrentValue.PollTimeoutSeconds, stoppingToken);
                delay = TimeSpan.FromSeconds(2);
                if (update is null) continue;

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IncomingMessageProcessor>().ProcessAsync(update, stoppingToken);
                // Gửi trả lời ngay, không chờ chu kỳ của NotificationDispatchWorker.
                await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Lỗi nhận tin Zalo: {Message}. Thử lại sau {Delay}s.", ex.Message, delay.TotalSeconds);
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
            }
        }
    }
}

/// <summary>Gửi các tin đến hạn trong outbox theo chu kỳ.</summary>
public sealed class NotificationDispatchWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<NotificationOptions> options, IOptionsMonitor<ZaloOptions> zalo,
    ILogger<NotificationDispatchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!zalo.CurrentValue.IsConfigured && !options.CurrentValue.DryRun) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CurrentValue.DispatchIntervalSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi gửi thông báo");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class LinkCodeAnnouncer
{
    /// <summary>Nếu chưa liên kết Zalo: tạo mã một lần và in ra console/log trên máy của chủ máy.</summary>
    public static async Task AnnounceIfUnlinkedAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var linking = scope.ServiceProvider.GetRequiredService<LinkingService>();
        if (await linking.GetActiveBindingAsync(NotificationService.ZaloBotChannel, ct) is not null) return;
        var code = await linking.CreateCodeAsync(NotificationService.ZaloBotChannel, ct);
        logger.LogWarning("Chưa liên kết Zalo. Nhắn cho bot: /lienket {Code}  (mã hết hạn sau 10 phút; tạo mã mới: chạy lại dịch vụ với tham số 'link')", code);
    }
}
