namespace WorkPlatform.Domain.Crm;

/// <summary>Bản cache tối thiểu của người dùng CRM. Không lưu SĐT hay hồ sơ cá nhân (06 §4).</summary>
public sealed class CrmUser
{
    public Guid CrmId { get; set; }
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? EmployeeCode { get; set; }
    public string? DepartmentCode { get; set; }
    public bool IsActive { get; set; }
    /// <summary>Vai trò CRM, nối bằng ';' (vd "Project Leader;R&amp;D").</summary>
    public string Roles { get; set; } = "";
    public bool IsDeleted { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset SyncedAtUtc { get; set; }
}
