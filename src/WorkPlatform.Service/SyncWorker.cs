using Microsoft.Extensions.Options;
using WorkPlatform.Application.Sync;

namespace WorkPlatform.Service;

/// <summary>
/// Chạy đồng bộ CRM định kỳ: danh mục (người dùng, phòng ban) và dự án + WBS.
/// Lỗi một lượt không làm dừng dịch vụ; lượt sau chạy theo lịch bình thường.
/// </summary>
public sealed class SyncWorker(
    IServiceScopeFactory scopes,
    IOptionsMonitor<SyncOptions> options,
    TimeProvider time,
    ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.Enabled)
        {
            logger.LogWarning("Đồng bộ CRM đang TẮT (Sync:Enabled=false).");
            return;
        }

        DateTimeOffset nextDirectory = time.GetUtcNow(), nextProjects = time.GetUtcNow();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        do
        {
            var now = time.GetUtcNow();
            var o = options.CurrentValue;
            if (now >= nextDirectory)
            {
                await RunAsync((s, ct) => s.SyncDirectoryAsync(ct), "directory", stoppingToken);
                nextDirectory = time.GetUtcNow().AddMinutes(o.DirectoryIntervalMinutes);
            }
            if (now >= nextProjects)
            {
                await RunAsync((s, ct) => s.SyncProjectsAsync(ct), "projects", stoppingToken);
                nextProjects = time.GetUtcNow().AddMinutes(o.ProjectsIntervalMinutes);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunAsync(Func<CrmSyncService, CancellationToken, Task> run, string kind, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await run(scope.ServiceProvider.GetRequiredService<CrmSyncService>(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // dịch vụ đang dừng
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Lỗi không mong đợi khi đồng bộ {Kind}", kind);
        }
    }
}
