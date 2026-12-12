using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Owner;
using WorkPlatform.Domain.Audit;
using WorkPlatform.Domain.Sync;
using WorkPlatform.Domain.Workflows;

namespace WorkPlatform.Application.Workflows;

/// <summary>
/// Chạy các workflow đến hạn. Mỗi lần chạy được ghi vào workflow_executions, duy nhất theo (WorkflowKey, TriggerRef),
/// nên gọi lặp lại (mỗi phút, hoặc sau khi khởi động lại máy) không chạy trùng. Thông báo đi qua outbox (chống trùng, giờ yên lặng).
/// </summary>
public sealed class WorkflowEngine(
    IPlatformDbContext db,
    IEnumerable<IWorkflow> workflows,
    OwnerResolver ownerResolver,
    LocalClock clock,
    IOptions<WorkflowOptions> options,
    ILogger<WorkflowEngine> logger)
{
    private static readonly TimeSpan StaleRunning = TimeSpan.FromMinutes(15);
    private readonly WorkflowOptions _opt = options.Value;

    public IReadOnlyList<IWorkflow> All => workflows.ToList();

    public IWorkflow? Find(string key) => workflows.FirstOrDefault(w => string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Một lượt kiểm tra: chạy các mốc lịch đến hạn và workflow sau đồng bộ (nếu có lượt đồng bộ mới).</summary>
    public async Task<IReadOnlyList<WorkflowExecution>> RunDueAsync(CancellationToken ct)
    {
        var done = new List<WorkflowExecution>();
        if (!_opt.Enabled) return done;

        var nowLocal = clock.NowLocal;
        var lastSync = await LastProjectSyncAsync(ct);
        foreach (var wf in workflows.Where(w => w.Enabled))
        {
            if (wf.TriggerKind == WorkflowTriggerKind.Schedule && wf.Schedule is { } schedule)
            {
                foreach (var slot in schedule.DueSlots(nowLocal, TimeSpan.FromMinutes(_opt.CatchUpMinutes)))
                {
                    var slotUtc = clock.ToUtc(slot);
                    if (wf.RequiresFreshCache && !IsFresh(lastSync, slotUtc))
                    {
                        logger.LogDebug("Workflow {Key} mốc {Slot}: chờ đồng bộ dữ liệu mới", wf.Key, slot);
                        continue; // thử lại ở lượt sau (vẫn trong cửa sổ chạy bù)
                    }
                    if (await RunAsync(wf, $"cron:{slot:yyyy-MM-ddTHH:mm}", slotUtc, ct) is { } e) done.Add(e);
                }
            }
            else if (wf.TriggerKind == WorkflowTriggerKind.AfterSync && lastSync is { } sync)
            {
                // Chỉ xét lượt đồng bộ mới nhất; các lượt cũ hơn đã bị thay thế bởi trạng thái hiện tại.
                if (await RunAsync(wf, $"sync:{sync.Id:N}", sync.FinishedAtUtc!.Value, ct) is { } e) done.Add(e);
            }
        }
        return done;
    }

    /// <summary>Chạy tay một workflow ngay (bỏ qua lịch và cờ Enabled), mỗi lần là một TriggerRef mới.</summary>
    public async Task<WorkflowExecution> RunManualAsync(string key, CancellationToken ct)
    {
        var wf = Find(key) ?? throw new ArgumentException($"Không có workflow '{key}'.", nameof(key));
        var now = clock.UtcNow;
        return await RunAsync(wf, $"manual:{now:yyyyMMddTHHmmssfff}", now, ct)
               ?? throw new InvalidOperationException("Không tạo được lần chạy.");
    }

    private async Task<WorkflowExecution?> RunAsync(IWorkflow wf, string triggerRef, DateTimeOffset scheduledFor, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var exec = await db.WorkflowExecutions.FirstOrDefaultAsync(e => e.WorkflowKey == wf.Key && e.TriggerRef == triggerRef, ct);
        if (exec is not null)
        {
            var retryable = exec.Status == WorkflowExecutionStatus.Failed
                            && exec.Attempts < _opt.MaxAttempts
                            && now - exec.StartedAtUtc >= TimeSpan.FromMinutes(_opt.RetryDelayMinutes * exec.Attempts);
            var crashed = exec.Status == WorkflowExecutionStatus.Running && now - exec.StartedAtUtc > StaleRunning
                          && exec.Attempts < _opt.MaxAttempts;
            if (!retryable && !crashed) return null; // đã xong / đã bỏ qua / đang chạy / hết lượt thử
        }
        else
        {
            exec = new WorkflowExecution { WorkflowKey = wf.Key, TriggerRef = triggerRef };
            db.WorkflowExecutions.Add(exec);
        }

        exec.Attempts++;
        exec.Status = WorkflowExecutionStatus.Running;
        exec.StartedAtUtc = now;
        exec.FinishedAtUtc = null;
        exec.Error = null;
        try
        {
            await db.SaveChangesAsync(ct); // unique (WorkflowKey, TriggerRef) chặn hai tiến trình cùng chạy
        }
        catch (DbUpdateException)
        {
            logger.LogDebug("Workflow {Key} {Trigger} đã được tạo ở nơi khác", wf.Key, triggerRef);
            return null;
        }

        try
        {
            var result = await ExecuteCoreAsync(wf, triggerRef, scheduledFor, ct);
            exec.Status = result.Status;
            exec.Summary = Trim(result.Summary);
            exec.NotificationsEnqueued += result.NotificationsEnqueued;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            exec.Status = WorkflowExecutionStatus.Failed;
            exec.Error = "Dừng do dịch vụ tắt.";
            await SaveFinalAsync(exec);
            throw;
        }
        catch (Exception ex)
        {
            exec.Status = WorkflowExecutionStatus.Failed;
            exec.Error = Trim($"{ex.GetType().Name}: {ex.Message}");
            logger.LogWarning("Workflow {Key} {Trigger} lỗi (lần {Attempt}/{Max}): {Message}",
                wf.Key, triggerRef, exec.Attempts, _opt.MaxAttempts, ex.Message);
        }

        await SaveFinalAsync(exec);
        logger.LogInformation("Workflow {Key} {Trigger}: {Status} – {Summary}", wf.Key, triggerRef, exec.Status, exec.Summary ?? exec.Error);
        return exec;
    }

    private async Task<WorkflowResult> ExecuteCoreAsync(IWorkflow wf, string triggerRef, DateTimeOffset scheduledFor, CancellationToken ct)
    {
        var owner = await ownerResolver.GetAsync(ct);
        if (owner is null) return WorkflowResult.Skipped("Chưa xác định chủ máy (Owner:CrmUserName) hoặc chưa đồng bộ người dùng.");

        var canNotify = await db.ChannelBindings.AsNoTracking()
            .AnyAsync(b => b.Channel == NotificationService.ZaloBotChannel && b.RevokedAtUtc == null, ct);
        var context = new WorkflowContext(wf.Key, triggerRef, scheduledFor, clock.Today, owner, canNotify);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(_opt.ExecutionTimeoutMinutes));
        try
        {
            var result = await wf.ExecuteAsync(context, timeout.Token);
            if (!canNotify && result.Status == WorkflowExecutionStatus.Succeeded && result.NotificationsEnqueued == 0)
                return result with { Summary = result.Summary + " (chưa liên kết Zalo nên không gửi tin)" };
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Quá {_opt.ExecutionTimeoutMinutes} phút.");
        }
    }

    private async Task SaveFinalAsync(WorkflowExecution exec)
    {
        exec.FinishedAtUtc = clock.UtcNow;
        db.AuditLogs.Add(new AuditLog
        {
            OccurredAtUtc = exec.FinishedAtUtc.Value,
            ActorType = "System",
            ActorId = "workflow-engine",
            Action = "workflow.run",
            TargetType = "Workflow",
            TargetId = exec.WorkflowKey,
            Outcome = exec.Status.ToString(),
            DetailsJson = System.Text.Json.JsonSerializer.Serialize(new { exec.TriggerRef, exec.Attempts, exec.NotificationsEnqueued }),
        });
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Không lưu được kết quả workflow {Key}", exec.WorkflowKey);
        }
    }

    private bool IsFresh(SyncRun? lastSync, DateTimeOffset slotUtc) =>
        lastSync?.FinishedAtUtc is { } f
        && f >= slotUtc - TimeSpan.FromMinutes(_opt.MaxDataAgeMinutes)
        && clock.UtcNow - f <= TimeSpan.FromMinutes(_opt.MaxDataAgeMinutes);

    private Task<SyncRun?> LastProjectSyncAsync(CancellationToken ct) =>
        db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == "projects" && r.FinishedAtUtc != null && r.Status != SyncStatus.Failed)
            .OrderByDescending(r => r.FinishedAtUtc).FirstOrDefaultAsync(ct);

    private static string? Trim(string? s) => s is { Length: > 1000 } ? s[..1000] : s;
}
