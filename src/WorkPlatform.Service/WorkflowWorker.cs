using Microsoft.Extensions.Options;
using WorkPlatform.Application.Workflows;

namespace WorkPlatform.Service;

/// <summary>Mỗi chu kỳ (mặc định 60 giây) chạy các workflow đến hạn. Logic và chống trùng nằm ở <see cref="WorkflowEngine"/>.</summary>
public sealed class WorkflowWorker(
    IServiceScopeFactory scopes, IOptions<WorkflowOptions> options, ILogger<WorkflowWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Workflow tự động đang tắt (Workflows:Enabled).");
            return;
        }
        // Chờ một chút để SyncWorker kịp đồng bộ lần đầu sau khi máy khởi động.
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.CheckIntervalSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi chạy workflow");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
