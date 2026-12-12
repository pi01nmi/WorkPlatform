namespace WorkPlatform.Domain.Crm;

public sealed class CrmWbsNode
{
    public Guid CrmId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ParentId { get; set; }
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Stage | Task</summary>
    public string Type { get; set; } = "";
    public int SortOrder { get; set; }
    public Guid? PicId { get; set; }
    /// <summary>Danh sách GUID người thực hiện, nối bằng ';'.</summary>
    public string AssigneeIds { get; set; } = "";
    /// <summary>NotStarted | InProgress | Completed | NotApplicable | Cancelled (chấp nhận giá trị lạ).</summary>
    public string Status { get; set; } = "";
    public decimal ProgressPercent { get; set; }
    public DateOnly? PlannedStart { get; set; }
    public DateOnly? PlannedEnd { get; set; }
    public DateOnly? ActualStart { get; set; }
    public DateOnly? ActualEnd { get; set; }
    public string? ScheduleHealth { get; set; }
    public bool IsDeleted { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset SyncedAtUtc { get; set; }
    /// <summary>Lần đầu nền tảng thấy việc này quá hạn (phục vụ cảnh báo, Phase 10).</summary>
    public DateTimeOffset? FirstSeenOverdueAtUtc { get; set; }

    public bool IsOpen =>
        !IsDeleted && Status is not ("Completed" or "Cancelled" or "NotApplicable");

    public bool IsOverdue(DateOnly today) => IsOpen && PlannedEnd is { } end && end < today;

    public IEnumerable<Guid> AssigneeIdList =>
        AssigneeIds.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse);

    public bool IsAssignedTo(Guid userId) => PicId == userId || AssigneeIdList.Contains(userId);
}
