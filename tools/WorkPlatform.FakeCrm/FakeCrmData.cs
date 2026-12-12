namespace WorkPlatform.FakeCrm;

/// <summary>
/// Dữ liệu GIẢ LẬP (hư cấu) mô phỏng cấu trúc response đã quan sát của Q ONE CRM (CRM_Analysis/05, 06).
/// Không chứa dữ liệu thật của công ty.
/// </summary>
public sealed class FakeCrmData
{
    public List<FakeUser> Users { get; } = [];
    public List<FakeDepartment> Departments { get; } = [];
    public List<FakeProject> Projects { get; } = [];
    public List<FakeApproval> Approvals { get; } = [];

    /// <summary>Suất ăn: ngày có ảnh thực đơn, ngày nghỉ, đăng ký của "tôi" (số thực đơn, ghi chú).</summary>
    public HashSet<DateOnly> MealMenuDates { get; } = [];
    public HashSet<DateOnly> MealHolidays { get; } = [];
    public Dictionary<DateOnly, (int Menu, string? Note)> MealRegistrations { get; } = [];
    public string MealCutoffTime { get; set; } = "09:15";
    public readonly Lock Gate = new();
    /// <summary>Test: hộp phê duyệt trả 503.</summary>
    public bool FailApprovals { get; set; }
    /// <summary>Test: /users trả 403 như với tài khoản nhân viên không có quyền quản trị.</summary>
    public bool ForbidUsers { get; set; }

    public static FakeCrmData CreateSample(DateOnly today)
    {
        var d = new FakeCrmData();
        d.Departments.AddRange([
            new("BOD", "Ban giám đốc", null, 0, "BOD", true),
            new("PRJ", "Phòng Dự án", "BOD", 1, "BOD/PRJ", true),
            new("RND", "Phòng R&D", "BOD", 1, "BOD/RND", true),
            new("SAL", "Phòng Kinh doanh", "BOD", 1, "BOD/SAL", true),
        ]);

        FakeUser U(int n, string user, string name, string dept, params string[] roles) =>
            new(G("u", n), user, $"{user}@example.test", name, true, roles, $"NV{n:000}", dept);
        var ceo = U(1, "ceo", "Nguyễn Văn Giám", "BOD", "CEO");
        var leader = U(2, "leader", "Trần Thị Trưởng", "PRJ", "Project Leader");
        var dev1 = U(3, "dev1", "Lê Văn Một", "RND", "R&D");
        var dev2 = U(4, "dev2", "Phạm Thị Hai", "RND", "R&D", "PI/PIC");
        var sale = U(5, "sale", "Hoàng Văn Bán", "SAL", "Sales");
        d.Users.AddRange([ceo, leader, dev1, dev2, sale]);

        for (var p = 1; p <= 7; p++)
        {
            var finished = p == 7;
            var proj = new FakeProject(G("p", p))
            {
                Code = $"DA-2026-{p:000}",
                Name = $"Dự án mẫu {p}",
                CustomerName = $"Khách hàng mẫu {(char)('A' + p - 1)}",
                ProjectType = p % 2 == 0 ? "Vision" : "Automation",
                Priority = "Normal",
                Status = "Completed", // hồ sơ đăng ký đã duyệt, KHÔNG có nghĩa dự án xong
                Summary1ProjectStatus = finished ? "Completed" : "Running",
                LifecycleBucket = finished ? "Finished" : "Executing",
                ScheduleHealth = p == 2 ? "Late" : p == 3 ? "AtRisk" : "OnTrack",
                LeaderId = leader.Id,
                PlannedStart = today.AddDays(-60),
                PlannedEnd = today.AddDays(30 + p),
                ProgressPercent = finished ? 100 : 10 * p,
                Members = [new(leader.Id, "Leader"), new(sale.Id, "Sales")],
            };
            var stage = new FakeWbsNode(G($"s{p}", 1), null, "01", "Triển khai", "Stage", 1, null, [], finished ? "Completed" : "InProgress",
                today.AddDays(-50), today.AddDays(20));
            proj.WbsNodes.Add(stage);
            // Dự án 1: việc khảo sát hoàn thành (trễ) ngay hôm nay ⇒ có số liệu "hoàn thành tuần này".
            proj.WbsNodes.Add(new(G($"t{p}", 1), stage.Id, "01.1", "Khảo sát hiện trạng", "Task", 1, dev1.Id, [dev1.Id], "Completed",
                today.AddDays(-50), today.AddDays(-40), p == 1 ? today : today.AddDays(-40)));
            proj.WbsNodes.Add(new(G($"t{p}", 2), stage.Id, "01.2", "Thiết kế giải pháp", "Task", 2, dev1.Id, [dev1.Id, dev2.Id],
                finished ? "Completed" : "InProgress", today.AddDays(-20), today.AddDays(-p))); // quá hạn p ngày
            proj.WbsNodes.Add(new(G($"t{p}", 3), stage.Id, "01.3", "Lập trình & kiểm thử", "Task", 3, dev2.Id, [dev2.Id],
                finished ? "Completed" : "NotStarted", today, today.AddDays(2))); // sắp đến hạn
            proj.WbsNodes.Add(new(G($"t{p}", 4), stage.Id, "01.4", "Nghiệm thu", "Task", 4, leader.Id, [],
                finished ? "Completed" : "NotStarted", today.AddDays(10), today.AddDays(20)));
            d.Projects.Add(proj);
        }
        d.Approvals.Add(new(G("a", 1), "OperationalRequest", "NP-2026-0412", "Đơn nghỉ phép 2 ngày – Phạm Thị Hai",
            "Trưởng bộ phận duyệt", "Phạm Thị Hai", DateTimeOffset.UtcNow.AddDays(-2)));
        d.Approvals.Add(new(G("a", 2), "ProjectReport", "BC-2026-W49", "Báo cáo tuần DA-2026-002",
            "Leader xem xét", "Lê Văn Một", DateTimeOffset.UtcNow.AddHours(-5)));
        // Suất ăn: hôm nay có ảnh và đã đăng ký Thực đơn 2; ngày mai chưa có ảnh, chưa đăng ký; ngày kia là ngày nghỉ.
        d.MealMenuDates.Add(today);
        d.MealRegistrations[today] = (2, null);
        d.MealRegistrations[today.AddDays(-1)] = (1, "Nhiều rau ít cơm");
        d.MealHolidays.Add(today.AddDays(2));
        return d;
    }

    /// <summary>GUID xác định theo khóa để dữ liệu ổn định giữa các lần chạy.</summary>
    public static Guid G(string prefix, int n)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"{prefix}-{n}"));
        return new Guid(bytes);
    }
}

public sealed record FakeUser(Guid Id, string UserName, string Email, string FullName, bool IsActive,
    string[] Roles, string EmployeeCode, string DepartmentCode);

public sealed record FakeDepartment(string Code, string Name, string? ParentCode, int Depth, string Path, bool IsActive);

public sealed record FakeMember(Guid UserId, string Role);

public sealed record FakeWbsNode(Guid Id, Guid? ParentId, string Code, string Name, string Type, int SortOrder,
    Guid? PicId, Guid[] AssigneeIds, string Status, DateOnly PlannedStart, DateOnly PlannedEnd, DateOnly? ActualEnd = null)
{
    public decimal ProgressPercent => Status == "Completed" ? 100 : Status == "InProgress" ? 50 : 0;
    public string ScheduleHealth => Status == "Completed" ? "Completed" : "OnTrack";
}

public sealed class FakeProject(Guid id)
{
    public Guid Id { get; } = id;
    public string Code { get; set; } = "";
    public int Revision { get; set; } = 1;
    public string Name { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string ProjectType { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "";
    public string Summary1ProjectStatus { get; set; } = "";
    public string LifecycleBucket { get; set; } = "";
    public string ScheduleHealth { get; set; } = "";
    public Guid LeaderId { get; set; }
    public DateOnly PlannedStart { get; set; }
    public DateOnly PlannedEnd { get; set; }
    public decimal ProgressPercent { get; set; }
    public List<FakeMember> Members { get; set; } = [];
    public List<FakeWbsNode> WbsNodes { get; } = [];
}

public sealed record FakeApproval(Guid Id, string TargetType, string TargetRef, string Title, string StepName,
    string RequestedByName, DateTimeOffset AssignedAtUtc);
