using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Crm;
using WorkPlatform.Domain.Audit;
using WorkPlatform.Domain.Crm;
using WorkPlatform.Domain.Sync;

namespace WorkPlatform.Application.Sync;

/// <summary>
/// Đồng bộ dữ liệu tối thiểu từ CRM vào cache cục bộ (chỉ đọc CRM).
/// Mỗi lần chạy ghi một <see cref="SyncRun"/>, lỗi từng phần ghi <see cref="SyncError"/>.
/// </summary>
public sealed class CrmSyncService(
    ICrmClient crm,
    IPlatformDbContext db,
    TimeProvider time,
    IOptions<SyncOptions> options,
    ILogger<CrmSyncService> logger)
{
    public const string DirectoryKind = "directory";
    public const string ProjectsKind = "projects";

    private readonly SyncOptions _opt = options.Value;

    public Task<SyncRun> SyncDirectoryAsync(CancellationToken ct) => RunAsync(DirectoryKind, SyncDirectoryCoreAsync, ct);

    public Task<SyncRun> SyncProjectsAsync(CancellationToken ct) => RunAsync(ProjectsKind, SyncProjectsCoreAsync, ct);

    private async Task<SyncRun> RunAsync(string kind, Func<SyncRun, CancellationToken, Task<Dictionary<string, object>>> body, CancellationToken ct)
    {
        var run = new SyncRun
        {
            Kind = kind,
            StartedAtUtc = time.GetUtcNow(),
            CorrelationId = Guid.NewGuid().ToString("N")[..12],
        };
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(ct);

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["SyncRunId"] = run.Id, ["CorrelationId"] = run.CorrelationId });
        logger.LogInformation("Bắt đầu đồng bộ {Kind}", kind);

        Dictionary<string, object> details = [];
        try
        {
            details = await body(run, ct);
            run.Status = run.Errors.Count == 0 ? SyncStatus.Succeeded : SyncStatus.PartiallySucceeded;
        }
        catch (CrmApiException ex)
        {
            AddError(run, ex.Endpoint, ex.StatusCode, ex.ErrorCode, ex.Message);
            run.Status = SyncStatus.Failed;
            logger.LogError(ex, "Đồng bộ {Kind} thất bại: {ErrorCode} tại {Endpoint}", kind, ex.ErrorCode, ex.Endpoint);
        }
        catch (TooManyItemErrorsException ex)
        {
            run.Status = SyncStatus.Failed;
            logger.LogError("Đồng bộ {Kind} dừng: {Message}", kind, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Status = SyncStatus.Failed;
            AddError(run, "", null, "Cancelled", "Bị hủy (dịch vụ dừng)");
            await FinishAsync(run, details, CancellationToken.None);
            throw;
        }

        await FinishAsync(run, details, ct);
        logger.LogInformation(
            "Kết thúc đồng bộ {Kind}: {Status}, đọc {Read}, thêm {Added}, đổi {Changed}, xóa {Removed}, lỗi {Errors}",
            kind, run.Status, run.ItemsRead, run.ItemsAdded, run.ItemsChanged, run.ItemsRemoved, run.Errors.Count);
        return run;
    }

    private async Task FinishAsync(SyncRun run, Dictionary<string, object> details, CancellationToken ct)
    {
        run.FinishedAtUtc = time.GetUtcNow();
        details["errors"] = run.Errors.Count;
        db.AuditLogs.Add(new AuditLog
        {
            OccurredAtUtc = run.FinishedAtUtc.Value,
            ActorType = "System",
            Action = $"crm.sync.{run.Kind}",
            TargetType = "SyncRun",
            TargetId = run.Id.ToString(),
            Outcome = run.Status.ToString(),
            DetailsJson = JsonSerializer.Serialize(details),
            CorrelationId = run.CorrelationId,
        });
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Danh mục: người dùng + phòng ban ----------------

    private async Task<Dictionary<string, object>> SyncDirectoryCoreAsync(SyncRun run, CancellationToken ct)
    {
        var lookup = await crm.GetUserLookupAsync(ct);
        IReadOnlyList<CrmUserDto> users;
        var usersSource = "/users";
        try
        {
            users = await crm.GetUsersAsync(ct);
        }
        catch (CrmApiException ex) when (ex.StatusCode == 403)
        {
            // /users cần quyền quản trị (OBSERVED: 403 với tài khoản nhân viên). Dùng /users/lookup thay thế:
            // có Id, UserName, FullName, DepartmentCode; không có Email, EmployeeCode, Roles, IsActive (coi là đang hoạt động).
            usersSource = "/users/lookup";
            logger.LogWarning("Không có quyền đọc /users (403), dùng /users/lookup thay thế (thiếu Email, EmployeeCode, Roles)");
            users = lookup
                .Select(l => new CrmUserDto(l.Id, l.UserName, null, l.FullName, true, null, null))
                .ToList();
        }
        var departments = await crm.GetDepartmentsAsync(ct);
        var now = time.GetUtcNow();

        var deptByUser = lookup.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First().DepartmentCode);

        // Người dùng
        var userCounter = new Counter();
        var existingUsers = await db.CrmUsers.ToDictionaryAsync(u => u.CrmId, ct);
        var seenUsers = new HashSet<Guid>();
        foreach (var dto in users)
        {
            userCounter.Read++;
            if (dto.Id == Guid.Empty || !seenUsers.Add(dto.Id))
            {
                AddItemError(run, "/users", "InvalidOrDuplicateKey", $"Bỏ qua người dùng có id rỗng/trùng: {dto.Id}");
                continue;
            }
            var roles = string.Join(';', (dto.Roles ?? []).Order(StringComparer.Ordinal));
            var dept = deptByUser.GetValueOrDefault(dto.Id);
            var hash = Hashing.Of(dto.UserName, dto.FullName, dto.Email, dto.EmployeeCode, dept, dto.IsActive, roles);

            if (!existingUsers.TryGetValue(dto.Id, out var user))
            {
                user = new CrmUser { CrmId = dto.Id };
                db.CrmUsers.Add(user);
                userCounter.Added++;
            }
            else if (user.Hash == hash && !user.IsDeleted)
            {
                user.SyncedAtUtc = now;
                continue;
            }
            else
            {
                userCounter.Changed++;
            }

            user.UserName = dto.UserName ?? "";
            user.FullName = dto.FullName ?? dto.UserName ?? "";
            user.Email = dto.Email;
            user.EmployeeCode = dto.EmployeeCode;
            user.DepartmentCode = dept;
            user.IsActive = dto.IsActive;
            user.Roles = roles;
            user.IsDeleted = false;
            user.Hash = hash;
            user.SyncedAtUtc = now;
        }
        userCounter.Removed += MarkMissingDeleted(run, "/users", existingUsers.Values, u => seenUsers.Contains(u.CrmId), u => u.IsDeleted, u => u.IsDeleted = true);

        // Phòng ban
        var deptCounter = new Counter();
        var existingDepts = await db.CrmDepartments.ToDictionaryAsync(d => d.Code, StringComparer.OrdinalIgnoreCase, ct);
        var seenDepts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in departments)
        {
            deptCounter.Read++;
            if (string.IsNullOrWhiteSpace(dto.Code) || !seenDepts.Add(dto.Code))
            {
                AddItemError(run, "/departments/lookup", "InvalidOrDuplicateKey", $"Bỏ qua phòng ban có mã rỗng/trùng: {dto.Code}");
                continue;
            }
            var hash = Hashing.Of(dto.Name, dto.ParentCode, dto.Depth, dto.Path, dto.IsActive);
            if (!existingDepts.TryGetValue(dto.Code, out var dept))
            {
                dept = new CrmDepartment { Code = dto.Code };
                db.CrmDepartments.Add(dept);
                deptCounter.Added++;
            }
            else if (dept.Hash == hash && !dept.IsDeleted)
            {
                dept.SyncedAtUtc = now;
                continue;
            }
            else
            {
                deptCounter.Changed++;
            }
            dept.Name = dto.Name ?? dto.Code;
            dept.ParentCode = dto.ParentCode;
            dept.Depth = dto.Depth;
            dept.Path = dto.Path;
            dept.IsActive = dto.IsActive;
            dept.IsDeleted = false;
            dept.Hash = hash;
            dept.SyncedAtUtc = now;
        }
        deptCounter.Removed += MarkMissingDeleted(run, "/departments/lookup", existingDepts.Values, d => seenDepts.Contains(d.Code), d => d.IsDeleted, d => d.IsDeleted = true);

        await db.SaveChangesAsync(ct);
        userCounter.AddTo(run);
        deptCounter.AddTo(run);
        return new() { ["users"] = userCounter, ["usersSource"] = usersSource, ["departments"] = deptCounter };
    }

    // ---------------- Dự án + WBS ----------------

    private async Task<Dictionary<string, object>> SyncProjectsCoreAsync(SyncRun run, CancellationToken ct)
    {
        var summaries = await crm.GetAllProjectsAsync(_opt.ProjectPageSize, ct);
        var now = time.GetUtcNow();
        var today = Today(now);

        var projectCounter = new Counter();
        var wbsCounter = new Counter();
        var skipped = 0;
        var existingProjects = await db.CrmProjects.ToDictionaryAsync(p => p.CrmId, ct);
        var seen = new HashSet<Guid>();

        foreach (var s in summaries)
        {
            projectCounter.Read++;
            if (s.Id == Guid.Empty || !seen.Add(s.Id))
            {
                AddItemError(run, "/projects", "InvalidOrDuplicateKey", $"Bỏ qua dự án có id rỗng/trùng: {s.Id}");
                continue;
            }

            var summaryHash = Hashing.Of(s.Code, s.Revision, s.Name, s.CustomerName, s.ProjectType, s.Priority, s.Status,
                s.LeaderId, s.PlannedStart, s.PlannedEnd, s.ProgressPercent, s.ScheduleHealth);
            existingProjects.TryGetValue(s.Id, out var project);

            if (project is { IsDeleted: false } && _opt.SkipUnchangedFinishedProjects &&
                project.DetailSyncedAtUtc is not null && !project.IsRunning && project.SummaryHash == summaryHash)
            {
                project.SyncedAtUtc = now;
                skipped++;
                continue;
            }

            CrmProjectDetailDto detail;
            try
            {
                detail = await crm.GetProjectAsync(s.Id, ct);
            }
            catch (CrmApiException ex)
            {
                AddItemError(run, ex.Endpoint, ex.ErrorCode, ex.Message, ex.StatusCode);
                continue;
            }

            var isNew = project is null;
            project ??= new CrmProject { CrmId = s.Id };
            var detailHash = ApplyProject(project, s, detail);
            project.SummaryHash = summaryHash;
            project.SyncedAtUtc = now;
            project.DetailSyncedAtUtc = now;

            if (isNew)
            {
                db.CrmProjects.Add(project);
                existingProjects[s.Id] = project;
                projectCounter.Added++;
            }
            else if (project.Hash != detailHash || project.IsDeleted)
            {
                projectCounter.Changed++;
            }
            project.Hash = detailHash;
            project.IsDeleted = false;

            await ReplaceMembersAsync(project.CrmId, detail.Members ?? [], ct);
            await SyncWbsAsync(run, project.CrmId, detail.WbsNodes ?? [], wbsCounter, now, today, ct);
            await db.SaveChangesAsync(ct);
        }

        var removedProjects = existingProjects.Values.Where(p => !seen.Contains(p.CrmId) && !p.IsDeleted).ToList();
        projectCounter.Removed += MarkMissingDeleted(run, "/projects", existingProjects.Values, p => seen.Contains(p.CrmId), p => p.IsDeleted, p => p.IsDeleted = true);
        if (removedProjects.Count > 0 && removedProjects.All(p => p.IsDeleted))
        {
            var ids = removedProjects.Select(p => p.CrmId).ToList();
            var nodes = await db.CrmWbsNodes.Where(n => ids.Contains(n.ProjectId) && !n.IsDeleted).ToListAsync(ct);
            foreach (var n in nodes) n.IsDeleted = true;
            wbsCounter.Removed += nodes.Count;
        }

        await db.SaveChangesAsync(ct);
        projectCounter.AddTo(run);
        wbsCounter.AddTo(run);
        return new() { ["projects"] = projectCounter, ["wbsNodes"] = wbsCounter, ["projectsSkippedUnchangedFinished"] = skipped };
    }

    private static string ApplyProject(CrmProject p, CrmProjectSummaryDto s, CrmProjectDetailDto d)
    {
        p.Code = d.Code ?? s.Code ?? "";
        p.Name = d.Name ?? s.Name ?? "";
        p.CustomerName = d.CustomerName ?? s.CustomerName;
        p.ProjectType = d.ProjectType ?? s.ProjectType;
        p.LeaderId = d.LeaderId ?? s.LeaderId;
        p.RegistrationStatus = d.Status ?? s.Status;
        p.ExecutionStatus = d.Summary1ProjectStatus;
        p.LifecycleBucket = d.LifecycleBucket;
        p.ScheduleHealth = d.ScheduleHealth ?? s.ScheduleHealth;
        p.ProgressPercent = d.ProgressPercent ?? s.ProgressPercent ?? 0;
        p.PlannedStart = d.PlannedStart ?? s.PlannedStart;
        p.PlannedEnd = d.PlannedEnd ?? s.PlannedEnd;
        var members = string.Join(';', (d.Members ?? []).Select(m => $"{m.UserId}:{m.Role}").Order(StringComparer.Ordinal));
        return Hashing.Of(p.Code, p.Name, p.CustomerName, p.ProjectType, p.LeaderId, p.RegistrationStatus, p.ExecutionStatus,
            p.LifecycleBucket, p.ScheduleHealth, p.ProgressPercent, p.PlannedStart, p.PlannedEnd, members);
    }

    private async Task ReplaceMembersAsync(Guid projectId, IReadOnlyList<CrmProjectMemberDto> members, CancellationToken ct)
    {
        var existing = await db.CrmProjectMembers.Where(m => m.ProjectId == projectId).ToListAsync(ct);
        db.CrmProjectMembers.RemoveRange(existing);
        foreach (var m in members.Where(m => m.UserId != Guid.Empty).DistinctBy(m => (m.UserId, m.Role)))
            db.CrmProjectMembers.Add(new CrmProjectMember { ProjectId = projectId, UserId = m.UserId, Role = m.Role ?? "" });
    }

    private async Task SyncWbsAsync(SyncRun run, Guid projectId, IReadOnlyList<CrmWbsNodeDto> nodes, Counter counter,
        DateTimeOffset now, DateOnly today, CancellationToken ct)
    {
        var existing = await db.CrmWbsNodes.Where(n => n.ProjectId == projectId).ToDictionaryAsync(n => n.CrmId, ct);
        var seen = new HashSet<Guid>();
        foreach (var dto in nodes)
        {
            counter.Read++;
            if (dto.Id == Guid.Empty || !seen.Add(dto.Id))
            {
                AddItemError(run, $"/projects/{projectId}", "InvalidOrDuplicateKey", $"Bỏ qua WBS có id rỗng/trùng: {dto.Id}");
                continue;
            }
            var assignees = string.Join(';', (dto.AssigneeIds ?? []).Distinct().Order());
            var hash = Hashing.Of(dto.ParentId, dto.Code, dto.Name, dto.Type, dto.SortOrder, dto.PicId, assignees, dto.Status,
                dto.ProgressPercent, dto.PlannedStart, dto.PlannedEnd, dto.ActualStart, dto.ActualEnd, dto.ScheduleHealth);

            if (!existing.TryGetValue(dto.Id, out var node))
            {
                node = new CrmWbsNode { CrmId = dto.Id, ProjectId = projectId };
                db.CrmWbsNodes.Add(node);
                counter.Added++;
            }
            else if (node.Hash != hash || node.IsDeleted)
            {
                counter.Changed++;
            }

            if (node.Hash != hash || node.IsDeleted)
            {
                node.ProjectId = projectId;
                node.ParentId = dto.ParentId;
                node.Code = dto.Code;
                node.Name = dto.Name ?? "";
                node.Type = dto.Type ?? "";
                node.SortOrder = dto.SortOrder;
                node.PicId = dto.PicId;
                node.AssigneeIds = assignees;
                node.Status = dto.Status ?? "";
                node.ProgressPercent = dto.ProgressPercent ?? 0;
                node.PlannedStart = dto.PlannedStart;
                node.PlannedEnd = dto.PlannedEnd;
                node.ActualStart = dto.ActualStart;
                node.ActualEnd = dto.ActualEnd;
                node.ScheduleHealth = dto.ScheduleHealth;
                node.IsDeleted = false;
                node.Hash = hash;
            }
            node.SyncedAtUtc = now;

            if (node.IsOverdue(today)) node.FirstSeenOverdueAtUtc ??= now;
            else node.FirstSeenOverdueAtUtc = null;
        }
        counter.Removed += MarkMissingDeleted(run, $"/projects/{projectId}", existing.Values, n => seen.Contains(n.CrmId), n => n.IsDeleted, n => n.IsDeleted = true);
    }

    // ---------------- Tiện ích ----------------

    /// <summary>
    /// Đánh dấu IsDeleted cho bản ghi không còn trong response. Nếu response rỗng trong khi cache đang có dữ liệu,
    /// coi là bất thường (lỗi quyền/API) và KHÔNG xóa gì.
    /// </summary>
    private int MarkMissingDeleted<T>(SyncRun run, string endpoint, IEnumerable<T> existing, Func<T, bool> isSeen,
        Func<T, bool> isDeleted, Action<T> markDeleted)
    {
        var active = existing.Where(e => !isDeleted(e)).ToList();
        var missing = active.Where(e => !isSeen(e)).ToList();
        if (missing.Count == 0) return 0;
        if (missing.Count == active.Count && active.Count > 0)
        {
            AddError(run, endpoint, null, "SuspiciousEmptyResponse",
                $"CRM không trả bản ghi nào trong khi cache có {active.Count}; giữ nguyên, không đánh dấu xóa.");
            return 0;
        }
        foreach (var m in missing) markDeleted(m);
        return missing.Count;
    }

    private void AddItemError(SyncRun run, string endpoint, string code, string message, int? status = null)
    {
        AddError(run, endpoint, status, code, message);
        logger.LogWarning("Lỗi đồng bộ mục {ErrorCode} tại {Endpoint}: {Message}", code, endpoint, message);
        if (run.Errors.Count > _opt.MaxItemErrorsPerRun)
            throw new TooManyItemErrorsException($"Vượt quá {_opt.MaxItemErrorsPerRun} lỗi trong một lượt đồng bộ.");
    }

    private void AddError(SyncRun run, string endpoint, int? status, string code, string message) =>
        run.Errors.Add(new SyncError
        {
            SyncRunId = run.Id,
            Endpoint = StripQuery(endpoint),
            HttpStatus = status,
            ErrorCode = code,
            Message = message.Length > 1000 ? message[..1000] : message,
            OccurredAtUtc = time.GetUtcNow(),
        });

    private static string StripQuery(string endpoint) => endpoint.Split('?', 2)[0];

    private DateOnly Today(DateTimeOffset nowUtc)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(_opt.TimeZoneId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, tz).DateTime);
    }

    private sealed class Counter
    {
        public int Read { get; set; }
        public int Added { get; set; }
        public int Changed { get; set; }
        public int Removed { get; set; }

        public void AddTo(SyncRun run)
        {
            run.ItemsRead += Read;
            run.ItemsAdded += Added;
            run.ItemsChanged += Changed;
            run.ItemsRemoved += Removed;
        }
    }

    private sealed class TooManyItemErrorsException(string message) : Exception(message);
}
