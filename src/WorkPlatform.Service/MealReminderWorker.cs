using Microsoft.Extensions.Options;
using WorkPlatform.Application.Meals;

namespace WorkPlatform.Service;

/// <summary>Kiểm tra định kỳ để nhắc thực đơn buổi sáng (logic ở <see cref="MealReminderService"/>).</summary>
public sealed class MealReminderWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<MealOptions> options, ILogger<MealReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.MorningReminderEnabled)
        {
            logger.LogInformation("Nhắc thực đơn buổi sáng đang tắt (Meals:MorningReminderEnabled).");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.CurrentValue.CheckIntervalMinutes));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await scope.ServiceProvider.GetRequiredService<MealReminderService>().RunOnceAsync(stoppingToken);
                if (outcome is MealReminderOutcome.Failed) logger.LogWarning("Chưa nhắc được thực đơn, sẽ thử lại ở chu kỳ sau.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi nhắc thực đơn");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
