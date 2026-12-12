namespace WorkPlatform.Domain.Sync;

public enum SyncStatus { Running, Succeeded, PartiallySucceeded, Failed }

public sealed class SyncRun
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Kind { get; set; } = "";
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public SyncStatus Status { get; set; } = SyncStatus.Running;
    public int ItemsRead { get; set; }
    public int ItemsAdded { get; set; }
    public int ItemsChanged { get; set; }
    public int ItemsRemoved { get; set; }
    public string CorrelationId { get; set; } = "";
    public List<SyncError> Errors { get; set; } = [];
}

public sealed class SyncError
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid SyncRunId { get; set; }
    /// <summary>Đường dẫn endpoint, không kèm query string.</summary>
    public string Endpoint { get; set; } = "";
    public int? HttpStatus { get; set; }
    public string ErrorCode { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTimeOffset OccurredAtUtc { get; set; }
}
