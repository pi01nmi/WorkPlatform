namespace WorkPlatform.Application.Crm;

// DTO phản ánh response OBSERVED của Q ONE CRM (/api/v1), xem CRM_Analysis/05 §2 và 06.
// Chỉ khai báo các trường nền tảng cần; trường lạ bị bỏ qua khi deserialize.

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total, int TotalPages);

public sealed record CrmUserDto(
    Guid Id, string? UserName, string? Email, string? FullName, bool IsActive,
    IReadOnlyList<string>? Roles, string? EmployeeCode);

public sealed record CrmUserLookupDto(Guid Id, string? UserName, string? FullName, string? DepartmentCode);

public sealed record CrmDepartmentDto(
    string Code, string? Name, string? ParentCode, int Depth, string? Path, string? RootName, bool IsActive);

public sealed record CrmProjectSummaryDto(
    Guid Id, string? Code, int Revision, string? Name, string? CustomerName, string? ProjectType,
    string? Priority, string? Status, Guid? LeaderId, DateOnly? PlannedStart, DateOnly? PlannedEnd,
    decimal? ProgressPercent, string? ScheduleHealth);

public sealed record CrmProjectMemberDto(Guid UserId, string? Role);

public sealed record CrmWbsNodeDto(
    Guid Id, Guid? ParentId, string? Code, string? Name, string? Type, int SortOrder,
    decimal? ProgressPercent, DateOnly? PlannedStart, DateOnly? PlannedEnd,
    DateOnly? ActualStart, DateOnly? ActualEnd, Guid? PicId, IReadOnlyList<Guid>? AssigneeIds,
    string? Status, string? ScheduleHealth);

public sealed record CrmProjectDetailDto(
    Guid Id, string? Code, string? Name, string? CustomerName, string? ProjectType, string? Status,
    string? Summary1ProjectStatus, string? LifecycleBucket, string? ScheduleHealth,
    decimal? ProgressPercent, Guid? LeaderId, DateOnly? PlannedStart, DateOnly? PlannedEnd,
    IReadOnlyList<CrmProjectMemberDto>? Members, IReadOnlyList<CrmWbsNodeDto>? WbsNodes);

// ---- Phase 8: phê duyệt và portfolio (05 §2.4, §2.8) ----

public sealed record CrmApprovalTaskDto(
    Guid Id, string? StepName, string? StepType, string? Status, DateTimeOffset? AssignedAtUtc, DateTimeOffset? DueAtUtc);

public sealed record CrmWorkflowInstanceDto(
    Guid Id, string? WorkflowName, string? TargetType, string? TargetRef, string? TargetTitle,
    string? Status, string? RequestedByName);

public sealed record CrmInboxItemDto(CrmApprovalTaskDto? Task, CrmWorkflowInstanceDto? Instance, bool CanApprove, string? VisibilityMode);

public sealed record CrmInboxGroupDto(
    string? GroupKey, string? TargetType, Guid TargetId, string? TargetRef, string? TargetTitle,
    DateTimeOffset? OldestWaitingAtUtc, int PendingTaskCount, IReadOnlyList<CrmInboxItemDto>? Items);

public sealed record CrmApprovalInboxDto(
    IReadOnlyList<CrmInboxGroupDto> Items, int Page, int PageSize, int Total, int TotalPages,
    IReadOnlyDictionary<string, int>? CountsByTargetType);

public sealed record CrmHealthDto(string? Overall, string? Schedule, string? Issues, string? Resource, string? Update);

public sealed record CrmPortfolioItemDto(
    Guid ProjectId, string? Code, string? Name, Guid? LeaderUserId, bool Mine,
    decimal? PlannedPercent, decimal? ActualPercent, decimal? BehindPoints, int? OverdueDays, int? RemainingDays,
    int? LateNodeCount, int? IssueOpen, int? WorkdaysSinceUpdate, CrmHealthDto? Health, string? Assessment);

public sealed record CrmPortfolioDto(DateOnly? Today, IReadOnlyList<CrmPortfolioItemDto> Items);

// ---- Suất ăn (OBSERVED 11/12/2026 trên /administration?view=meal-register, xem CRM_Analysis/05 §2.10) ----
// Thực đơn chỉ có dạng ẢNH: trường "options" trả về rỗng nên không được khai báo ở đây.

/// <summary>Một ngày có thực đơn. <c>updatedAtUtc</c> không có hậu tố Z, được hiểu là UTC.</summary>
public sealed record CrmMealMenuDto(DateOnly Date, string? Note, bool HasImage, string? ImageFileName, DateTime? UpdatedAtUtc);

public sealed record CrmMealImage(byte[] Content, string ContentType, string? FileName);

public sealed record CrmMealDayDto(DateOnly Date, string? DayType, bool IsMealDay, bool CutoffPassed, bool IsPastDate);

public sealed record CrmMealCellDto(
    DateOnly Date, bool IsRegistered, int Quantity, int GuestCount, string? Note, bool SuggestedCancellation,
    int? MenuNumber, bool IsSet, string? Floor);

/// <summary>Lịch suất ăn "của tôi" trong tháng – "tôi" là danh tính của credential đang dùng.</summary>
public sealed record CrmMyMealsDto(
    int Year, int Month, IReadOnlyList<CrmMealDayDto>? Days, IReadOnlyList<CrmMealCellDto>? Cells,
    int RegisteredDays, int TotalPortions, string? CutoffTime, DateOnly? OpenDate);
