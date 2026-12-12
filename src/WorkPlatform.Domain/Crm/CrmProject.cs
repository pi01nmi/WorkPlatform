namespace WorkPlatform.Domain.Crm;

public sealed class CrmProject
{
    public Guid CrmId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? CustomerName { get; set; }
    public string? ProjectType { get; set; }
    public Guid? LeaderId { get; set; }

    /// <summary>
    /// Trạng thái HỒ SƠ ĐĂNG KÝ (Completed = đã duyệt đăng ký), KHÔNG phải dự án đã xong. Xem 06 §2.7.
    /// </summary>
    public string? RegistrationStatus { get; set; }

    /// <summary>Trạng thái thực hiện: Running | Completed | Cancelled (nếu CRM trả về).</summary>
    public string? ExecutionStatus { get; set; }

    /// <summary>Executing | Finished | Cancelled (nếu CRM trả về).</summary>
    public string? LifecycleBucket { get; set; }

    public string? ScheduleHealth { get; set; }
    public decimal ProgressPercent { get; set; }
    public DateOnly? PlannedStart { get; set; }
    public DateOnly? PlannedEnd { get; set; }
    public bool IsDeleted { get; set; }
    /// <summary>Hash của bản tóm tắt trong danh sách /projects (để quyết định có cần đọc chi tiết không).</summary>
    public string SummaryHash { get; set; } = "";
    /// <summary>Hash của bản chi tiết /projects/{id} (không gồm WBS).</summary>
    public string Hash { get; set; } = "";
    public DateTimeOffset SyncedAtUtc { get; set; }
    public DateTimeOffset? DetailSyncedAtUtc { get; set; }

    public List<CrmProjectMember> Members { get; set; } = [];
    public List<CrmWbsNode> WbsNodes { get; set; } = [];

    /// <summary>Dự án còn đang thực hiện hay không, dựa trên trường thực hiện chứ không dựa trên trạng thái đăng ký.</summary>
    public bool IsRunning =>
        !IsDeleted &&
        (ExecutionStatus is not null
            ? string.Equals(ExecutionStatus, "Running", StringComparison.OrdinalIgnoreCase)
            : LifecycleBucket is null || string.Equals(LifecycleBucket, "Executing", StringComparison.OrdinalIgnoreCase));
}

public sealed class CrmProjectMember
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "";
}
