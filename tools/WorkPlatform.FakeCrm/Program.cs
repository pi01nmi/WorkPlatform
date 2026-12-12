using WorkPlatform.FakeCrm;

// CRM GIẢ LẬP cho phát triển/kiểm thử khi chưa có credential thật của NMI.
// Mô phỏng: /api/v1/users, /users/lookup, /departments/lookup, /projects (phân trang), /projects/{id}.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(_ => FakeCrmData.CreateSample(DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7))));
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var a = new FakeAuthState();
    a.UserName = cfg["FakeCrm:UserName"] ?? a.UserName;
    a.Password = cfg["FakeCrm:Password"] ?? a.Password;
    a.AccessTokenSeconds = cfg.GetValue("FakeCrm:AccessTokenSeconds", a.AccessTokenSeconds);
    return a;
});

var app = builder.Build();
var apiKey = app.Configuration["FakeCrm:ApiKey"] ?? "local-dev-key"; // key GIẢ, không phải secret
var headerName = app.Configuration["FakeCrm:ApiKeyHeaderName"] ?? "X-Api-Key";
var failFirst = app.Configuration.GetValue("FakeCrm:FailFirstRequests", 0);
var requestCount = 0;

// Đăng nhập (OBSERVED): POST /auth/login, /auth/refresh. Nằm ngoài filter xác thực.
var auth = app.MapGroup("/api/v1/auth");
auth.MapPost("/login", (FakeAuthState a, LoginRequest req) =>
{
    Interlocked.Increment(ref a.LoginCount);
    if (!string.Equals(req.UserNameOrEmail, a.UserName, StringComparison.OrdinalIgnoreCase) || req.Password != a.Password)
        return Results.Problem(statusCode: 401, title: "invalid_credentials");
    return Results.Ok(a.Issue());
});
auth.MapPost("/refresh", (FakeAuthState a, RefreshRequest req) =>
{
    Interlocked.Increment(ref a.RefreshCount);
    return req.RefreshToken is { } t && a.UseRefresh(t)
        ? Results.Ok(a.Issue())
        : Results.Problem(statusCode: 401, title: "invalid_refresh_token");
});

var api = app.MapGroup("/api/v1");
api.AddEndpointFilter(async (ctx, next) =>
{
    var http = ctx.HttpContext;
    var authz = http.Request.Headers.Authorization.ToString();
    var bearerOk = authz.StartsWith("Bearer ", StringComparison.Ordinal) &&
                   http.RequestServices.GetRequiredService<FakeAuthState>().IsValidAccess(authz["Bearer ".Length..]);
    if (!bearerOk && http.Request.Headers[headerName] != apiKey)
    {
        http.Response.Headers.WWWAuthenticate = "Bearer";
        return Results.Problem(statusCode: 401, title: "unauthorized");
    }
    if (Interlocked.Increment(ref requestCount) <= failFirst)
        return Results.Problem(statusCode: 503, title: "service_unavailable");
    return await next(ctx);
});

api.MapGet("/users", (FakeCrmData d) =>
{
    if (d.ForbidUsers) return Results.Problem(statusCode: 403, title: "forbidden");
    lock (d.Gate)
        return Results.Ok(d.Users.Select(u => new
        {
            u.Id, u.UserName, u.Email, u.FullName, u.IsActive, roles = u.Roles, roleIds = Array.Empty<Guid>(),
            employeeProfileId = Guid.Empty, u.EmployeeCode, isEmployeeEligible = true, accountGroupIds = Array.Empty<Guid>(),
        }).ToList());
});

api.MapGet("/users/lookup", (FakeCrmData d) =>
{
    lock (d.Gate)
        return Results.Ok(d.Users.Select(u => new { u.Id, u.UserName, u.FullName, profileImageUrl = (string?)null, u.DepartmentCode }).ToList());
});

api.MapGet("/departments/lookup", (FakeCrmData d) =>
{
    lock (d.Gate)
        return Results.Ok(d.Departments.Select(x => new
        {
            x.Code, x.Name, x.ParentCode, x.Depth, x.Path, rootName = "Công ty", x.IsActive,
        }).ToList());
});

api.MapGet("/projects", (FakeCrmData d, int page = 1, int pageSize = 20) =>
{
    page = Math.Max(page, 1);
    pageSize = Math.Clamp(pageSize, 1, 200);
    lock (d.Gate)
    {
        var total = d.Projects.Count;
        var items = d.Projects.Skip((page - 1) * pageSize).Take(pageSize).Select(p => new
        {
            p.Id, p.Code, p.Revision, p.Name, p.CustomerName, p.ProjectType, p.Priority, p.Status, p.LeaderId,
            plannedStart = p.PlannedStart, plannedEnd = (DateOnly?)p.PlannedEnd, p.ProgressPercent, p.ScheduleHealth,
            progressWorkPending = false,
        }).ToList();
        return Results.Ok(new { items, page, pageSize, total, totalPages = (int)Math.Ceiling(total / (double)pageSize) });
    }
});

api.MapGet("/projects/{id:guid}", (FakeCrmData d, Guid id) =>
{
    lock (d.Gate)
    {
        var p = d.Projects.FirstOrDefault(x => x.Id == id);
        if (p is null) return Results.Problem(statusCode: 404, title: "not_found");
        return Results.Ok(new
        {
            p.Id, p.Code, p.Revision, p.Name, p.ProjectType, p.Priority, p.Status, p.Summary1ProjectStatus, p.LifecycleBucket,
            p.ScheduleHealth, p.ProgressPercent, p.CustomerName, p.LeaderId, p.PlannedStart, p.PlannedEnd,
            members = p.Members.Select(m => new { m.UserId, m.Role }),
            milestones = Array.Empty<object>(),
            wbsNodes = p.WbsNodes.Select(n => new
            {
                n.Id, n.ParentId, n.Code, n.Name, n.Type, n.SortOrder, plannedMandays = 1.5m, actualMandays = 0m,
                progressWeight = 1, n.ProgressPercent, n.PlannedStart, n.PlannedEnd,
                actualStart = (DateOnly?)null, actualEnd = n.ActualEnd, n.PicId, n.AssigneeIds, n.Status, n.ScheduleHealth,
                statusReason = (string?)null, rowVersion = "AAAAAAAAB9E=",
            }),
        });
    }
});

api.MapGet("/approval-tasks/mine/inbox/groups", (FakeCrmData d, int page = 1, int pageSize = 20) =>
{
    if (d.FailApprovals) return Results.Problem("Giả lập lỗi hộp phê duyệt", statusCode: 503);
    lock (d.Gate)
    {
        var groups = d.Approvals.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).Select(a => new
        {
            groupKey = $"{a.TargetType}:{a.Id}", targetType = a.TargetType, targetId = a.Id, targetRef = a.TargetRef,
            targetTitle = a.Title, targetGroupId = (string?)null, stepOrder = 1, candidateSignature = "x",
            oldestWaitingAtUtc = a.AssignedAtUtc, pendingTaskCount = 1,
            items = new[]
            {
                new
                {
                    task = new { id = Guid.NewGuid(), workflowInstanceId = a.Id, stepOrder = 1, stepName = a.StepName, stepType = "Approval",
                                 status = "Pending", assignedAtUtc = a.AssignedAtUtc, dueAtUtc = (DateTimeOffset?)null },
                    instance = new { id = a.Id, workflowName = "Quy trình mẫu", targetType = a.TargetType, targetId = a.Id,
                                     targetRef = a.TargetRef, targetTitle = a.Title, status = "InProgress", requestedByName = a.RequestedByName },
                    canApprove = true, canReject = true, visibilityMode = "Actionable", delegatedFromUserId = (Guid?)null, overrideApproval = false,
                },
            },
        }).ToList();
        var counts = d.Approvals.GroupBy(a => a.TargetType).ToDictionary(g => g.Key, g => g.Count());
        var total = d.Approvals.Count;
        return Results.Ok(new { items = groups, page, pageSize, total, totalPages = (int)Math.Ceiling(total / (double)pageSize), countsByTargetType = counts });
    }
});

api.MapGet("/project-reviews/portfolio", (FakeCrmData d) =>
{
    static string Light(string h) => h switch { "Late" => "Red", "AtRisk" => "Amber", _ => "Green" };
    lock (d.Gate)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        return Results.Ok(new
        {
            today,
            settings = new { scheduleAmberPoints = 5, scheduleRedPoints = 15 },
            issuesAvailable = true,
            items = d.Projects.Select(p => new
            {
                projectId = p.Id, code = p.Code, name = p.Name, customerName = p.CustomerName, leaderUserId = p.LeaderId, mine = false,
                plannedPercent = Math.Min(100, p.ProgressPercent + (p.ScheduleHealth == "Late" ? 20 : 5)), actualPercent = p.ProgressPercent,
                behindPoints = p.ScheduleHealth == "Late" ? 20 : 5, overdueDays = 0, remainingDays = p.PlannedEnd.DayNumber - today.DayNumber,
                lateNodeCount = p.WbsNodes.Count(n => n.Status != "Completed" && n.PlannedEnd < today),
                issueOpen = p.ScheduleHealth == "Late" ? 2 : 0, workdaysSinceUpdate = 1,
                health = new { overall = Light(p.ScheduleHealth), schedule = Light(p.ScheduleHealth), issues = "Green", resource = "Green", update = "Green" },
                assessment = (string?)null,
            }),
        });
    }
});

// ---- Suất ăn (mô phỏng response OBSERVED 11/12/2026) ----
// Ảnh PNG 1x1 GIẢ, thay cho ảnh thực đơn thật.
var fakeMenuImage = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

api.MapGet("/timesheets/administration/meals/menus", (FakeCrmData d, DateOnly from, DateOnly to) =>
{
    lock (d.Gate)
        return Results.Ok(d.MealMenuDates.Where(x => x >= from && x <= to).Order().Select(x => new
        {
            date = x, options = Array.Empty<object>(), note = (string?)null, hasImage = true,
            imageFileName = $"menu-{x:yyyyMMdd}.png", updatedAtUtc = x.AddDays(-1).ToDateTime(new TimeOnly(6, 16, 52)).ToString("yyyy-MM-ddTHH:mm:ss.fffffff"),
        }).ToList());
});

api.MapGet("/timesheets/administration/meals/menus/{date}/image", (FakeCrmData d, DateOnly date) =>
{
    lock (d.Gate)
        return d.MealMenuDates.Contains(date)
            ? Results.File(fakeMenuImage, "image/png", $"menu-{date:yyyyMMdd}.png")
            : Results.Problem(statusCode: 404, title: "not_found");
});

api.MapGet("/timesheets/administration/meals/mine", (FakeCrmData d, int year, int month) =>
{
    var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
    lock (d.Gate)
    {
        var dates = Enumerable.Range(1, DateTime.DaysInMonth(year, month)).Select(n => new DateOnly(year, month, n)).ToList();
        var days = dates.Select(x => new
        {
            date = x, dayType = d.MealHolidays.Contains(x) ? "HOLIDAY" : "WORKING", isMealDay = !d.MealHolidays.Contains(x),
            cutoffPassed = x < today, isPastDate = x < today,
        }).ToList();
        var cells = dates.Where(x => !d.MealHolidays.Contains(x)).Select(x => d.MealRegistrations.TryGetValue(x, out var r)
            ? new { date = x, isRegistered = true, quantity = 1, guestCount = 0, note = r.Note, suggestedCancellation = false, menuNumber = r.Menu, isSet = true, floor = "8" }
            : new { date = x, isRegistered = false, quantity = 0, guestCount = 0, note = (string?)null, suggestedCancellation = false, menuNumber = 1, isSet = false, floor = "8" }).ToList();
        return Results.Ok(new
        {
            year, month, days, cells, registeredDays = cells.Count(c => c.isRegistered), totalPortions = cells.Sum(c => c.quantity),
            cutoffTime = d.MealCutoffTime, cutoffDaysBefore = 0, openDate = today,
        });
    }
});

// Không mô phỏng endpoint ghi: mọi POST/PUT/DELETE trả 405 để phát hiện nếu connector lỡ gửi lệnh ghi.
app.MapMethods("/api/v1/{**rest}", ["POST", "PUT", "PATCH", "DELETE"], () => Results.StatusCode(405));

app.Run();

internal sealed record LoginRequest(string? UserNameOrEmail, string? Password, bool RememberMe);
internal sealed record RefreshRequest(string? RefreshToken);

