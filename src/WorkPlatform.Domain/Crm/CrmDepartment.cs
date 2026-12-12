namespace WorkPlatform.Domain.Crm;

/// <summary>Phòng ban CRM. Khóa là <c>code</c> vì <c>/departments/lookup</c> không trả id.</summary>
public sealed class CrmDepartment
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ParentCode { get; set; }
    public int Depth { get; set; }
    public string? Path { get; set; }
    public bool IsActive { get; set; }
    public bool IsDeleted { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset SyncedAtUtc { get; set; }
}
