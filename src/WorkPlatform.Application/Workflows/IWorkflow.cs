using WorkPlatform.Application.Owner;
using WorkPlatform.Domain.Workflows;

namespace WorkPlatform.Application.Workflows;

/// <param name="TriggerRef">Mốc kích hoạt, vd "cron:2026-12-10T07:45", "sync:{id}", "manual:{ticks}".</param>
/// <param name="CanNotify">Đã liên kết Zalo: được đưa tin vào hàng đợi. Nếu false, workflow chỉ cập nhật trạng thái.</param>
public sealed record WorkflowContext(
    string WorkflowKey, string TriggerRef, DateTimeOffset ScheduledForUtc, DateOnly Today, OwnerInfo Owner, bool CanNotify)
{
    public string IdempotencyKey(string? suffix = null) => $"wf:{WorkflowKey}:{suffix ?? TriggerRef}";
    public bool IsManual => TriggerRef.StartsWith("manual:", StringComparison.Ordinal);
    /// <summary>Khóa chống trùng theo kỳ (ngày/tuần) cho chạy theo lịch; chạy tay thì mỗi lần một khóa riêng.</summary>
    public string PeriodKey(string period) => IsManual ? IdempotencyKey() : IdempotencyKey(period);
    public string Category => $"workflow:{WorkflowKey}";
}

public sealed record WorkflowResult(WorkflowExecutionStatus Status, string Summary, int NotificationsEnqueued = 0)
{
    public static WorkflowResult Skipped(string reason) => new(WorkflowExecutionStatus.Skipped, reason);
    public static WorkflowResult Sent(string summary, int count = 1) => new(WorkflowExecutionStatus.Succeeded, summary, count);
}

public enum WorkflowTriggerKind { Schedule, AfterSync }

/// <summary>Một workflow viết bằng code: Trigger (lịch hoặc sau đồng bộ) → Condition → Action (đưa tin vào outbox).</summary>
public interface IWorkflow
{
    string Key { get; }
    string Name { get; }
    WorkflowTriggerKind TriggerKind { get; }
    /// <summary>Lịch chạy (chỉ với TriggerKind.Schedule).</summary>
    ScheduleOptions? Schedule { get; }
    bool Enabled { get; }
    /// <summary>Cần cache dự án mới (đồng bộ gần đây) trước khi chạy.</summary>
    bool RequiresFreshCache { get; }
    Task<WorkflowResult> ExecuteAsync(WorkflowContext context, CancellationToken ct);
}
