namespace WorkPlatform.Domain.Audit;

/// <summary>Nhật ký append-only. Không ghi secret và dữ liệu mức Cấm/Cao.</summary>
public sealed class AuditLog
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    /// <summary>User | System | Admin</summary>
    public string ActorType { get; set; } = "System";
    public string? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string Outcome { get; set; } = "";
    public string? DetailsJson { get; set; }
    public string? CorrelationId { get; set; }
}
