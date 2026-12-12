namespace WorkPlatform.Domain.Workflows;

public enum WorkflowExecutionStatus { Running, Succeeded, Skipped, Failed }

/// <summary>
/// Một lần chạy workflow. Duy nhất theo (WorkflowKey, TriggerRef), ví dụ "cron:2026-12-10T07:45" hoặc "sync:{syncRunId}",
/// nên chạy lại cùng một mốc không tạo thêm lần chạy và không gửi trùng.
/// </summary>
public sealed class WorkflowExecution
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string WorkflowKey { get; set; } = "";
    public string TriggerRef { get; set; } = "";
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public WorkflowExecutionStatus Status { get; set; } = WorkflowExecutionStatus.Running;
    public int Attempts { get; set; }
    /// <summary>Tóm tắt kết quả (vd "3 việc quá hạn, đã đưa 1 tin vào hàng đợi" hoặc lý do bỏ qua).</summary>
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public int NotificationsEnqueued { get; set; }
}

/// <summary>
/// Ảnh chụp trạng thái để phát hiện thay đổi từ CRM (CRM không có webhook).
/// Kind: "assigned" | "overdue" | "team-late" | "health" | "approval". Lần đầu một Kind chưa có dòng nào thì chỉ ghi baseline, không báo.
/// </summary>
public sealed class ChangeSnapshot
{
    public string Kind { get; set; } = "";
    public string ItemKey { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset FirstSeenAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
