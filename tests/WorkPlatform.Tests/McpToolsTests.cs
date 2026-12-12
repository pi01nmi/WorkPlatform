using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WorkPlatform.Application.Sync;
using WorkPlatform.Infrastructure.Persistence;
using WorkPlatform.Mcp;

namespace WorkPlatform.Tests;

public class McpToolsTests
{
    private static async Task<TestHost> SyncedHostAsync(string? ownerUserName = "dev1")
    {
        var host = await TestHost.StartAsync(
            extra: new() { ["Owner:CrmUserName"] = ownerUserName },
            configure: s => s.AddSingleton<ToolRunner>().AddScoped<WorkTools>().AddScoped<StatusTools>());
        await using var scope = host.Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<CrmSyncService>();
        await sync.SyncDirectoryAsync(default);
        await sync.SyncProjectsAsync(default);
        return host;
    }

    private static string TextOf(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static JsonElement JsonOf(CallToolResult r)
    {
        Assert.NotEqual(true, r.IsError);
        return JsonDocument.Parse(TextOf(r)).RootElement;
    }

    private static async Task<T> WithTools<T>(TestHost host, Func<WorkTools, Task<T>> f)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await f(scope.ServiceProvider.GetRequiredService<WorkTools>());
    }

    [Fact]
    public async Task My_tasks_returns_overdue_with_source_and_validates_input()
    {
        await using var host = await SyncedHostAsync();

        var overdue = JsonOf(await WithTools(host, t => t.GetMyTasks("overdue")));
        Assert.Equal("cache", overdue.GetProperty("source").GetString());
        Assert.Equal(6, overdue.GetProperty("total").GetInt32());
        Assert.False(overdue.GetProperty("truncated").GetBoolean());
        Assert.Equal(6, overdue.GetProperty("items")[0].GetProperty("daysLate").GetInt32()); // trễ nhất trước
        Assert.NotNull(overdue.GetProperty("dataAsOf").GetString());

        var open = JsonOf(await WithTools(host, t => t.GetMyTasks("all_open")));
        Assert.True(open.GetProperty("total").GetInt32() >= 6);

        var bad = await WithTools(host, t => t.GetMyTasks("yesterday"));
        Assert.True(bad.IsError);
        Assert.Contains("range không hợp lệ", TextOf(bad));

        var badDays = await WithTools(host, t => t.GetMyTasks("upcoming", 90));
        Assert.True(badDays.IsError);
    }

    [Fact]
    public async Task Projects_status_and_employee_search_do_not_leak_contact_data()
    {
        await using var host = await SyncedHostAsync();

        var mine = JsonOf(await WithTools(host, t => t.GetMyProjects()));
        Assert.Equal(6, mine.GetProperty("total").GetInt32());

        var ambiguous = JsonOf(await WithTools(host, t => t.GetProjectStatus("Dự án mẫu")));
        Assert.True(ambiguous.GetProperty("ambiguous").GetBoolean());

        var st = JsonOf(await WithTools(host, t => t.GetProjectStatus("DA-2026-002")));
        Assert.Equal("DA-2026-002", st.GetProperty("project").GetProperty("code").GetString());
        Assert.Equal("crm-live", st.GetProperty("portfolio").GetProperty("source").GetString());
        Assert.Equal("Red", st.GetProperty("portfolio").GetProperty("health").GetProperty("overall").GetString());
        Assert.Equal(1, st.GetProperty("topOverdue").GetArrayLength());

        var notFound = await WithTools(host, t => t.GetProjectStatus("KHONG-CO"));
        Assert.True(notFound.IsError);

        var emp = await WithTools(host, t => t.FindEmployees("Một"));
        var empJson = JsonOf(emp);
        Assert.Equal("dev1", empJson.GetProperty("items")[0].GetProperty("userName").GetString());
        Assert.DoesNotContain("@", TextOf(emp)); // không trả email

        var tooShort = await WithTools(host, t => t.FindEmployees("a"));
        Assert.True(tooShort.IsError);
    }

    [Fact]
    public async Task Approvals_statistics_and_report_tools_work_and_are_audited()
    {
        await using var host = await SyncedHostAsync();

        var ap = JsonOf(await WithTools(host, t => t.GetPendingApprovals()));
        Assert.Equal("crm-live", ap.GetProperty("source").GetString());
        Assert.Equal(2, ap.GetProperty("total").GetInt32());
        var filtered = JsonOf(await WithTools(host, t => t.GetPendingApprovals("projectreport")));
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());

        var stats = JsonOf(await WithTools(host, t => t.GetWorkStatistics()));
        Assert.Equal(6, stats.GetProperty("statistics").GetProperty("overdue").GetInt32());

        var text = TextOf(await WithTools(host, t => t.GenerateWorkReport()));
        Assert.Contains("Báo cáo tuần", text);
        var excel = TextOf(await WithTools(host, t => t.GenerateWorkReport("excel")));
        var path = excel[(excel.LastIndexOf(": ", StringComparison.Ordinal) + 2)..].Trim();
        Assert.True(File.Exists(path));
        Assert.True((await WithTools(host, t => t.GenerateWorkReport("pdf"))).IsError);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var audits = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "mcp.tool").ToListAsync();
        Assert.Equal(6, audits.Count);
        Assert.Contains(audits, a => a.TargetId == "generate_work_report" && a.Outcome == "Rejected");
        Assert.All(audits, a => Assert.Equal("claude-desktop", a.ActorId));
    }

    [Fact]
    public async Task Missing_owner_is_reported_clearly()
    {
        await using var host = await SyncedHostAsync(ownerUserName: "khong-ton-tai");
        var r = await WithTools(host, t => t.GetMyTasks());
        Assert.True(r.IsError);
        Assert.Contains("Owner:CrmUserName", TextOf(r));
    }

    [Fact]
    public async Task Crm_errors_are_returned_as_tool_errors_not_exceptions()
    {
        await using var host = await TestHost.StartAsync(apiKey: "wrong",
            configure: s => s.AddSingleton<ToolRunner>().AddScoped<WorkTools>());
        var r = await WithTools(host, t => t.GetPendingApprovals());
        Assert.True(r.IsError);
        Assert.Contains("hộp phê duyệt", TextOf(r));
    }

    /// <summary>
    /// Kiểm thử giao thức thật: khởi chạy WorkPlatform.Mcp như Claude Desktop (tiến trình con, stdio),
    /// liệt kê tool và gọi tool trên cơ sở dữ liệu đã đồng bộ. CRM trỏ tới địa chỉ không tồn tại nên phần crm-live phải lỗi êm.
    /// </summary>
    [Fact]
    public async Task Stdio_server_lists_tools_and_answers_like_claude_desktop()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp-mcp-{Guid.NewGuid():N}.db");
        await using (var host = await SyncedHostAsync())
        {
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await db.Database.ExecuteSqlAsync($"VACUUM INTO {dbPath}");
        }

        // Chạy từ thư mục build của chính WorkPlatform.Mcp (có deps.json riêng), giống cấu hình Claude Desktop.
        var testBin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var tfm = testBin.Name; var configuration = testBin.Parent!.Name;
        var repoRoot = testBin.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var mcpDll = Path.Combine(repoRoot, "src", "WorkPlatform.Mcp", "bin", configuration, tfm, "WorkPlatform.Mcp.dll");
        Assert.True(File.Exists(mcpDll), mcpDll);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "workplatform-test",
            Command = "dotnet",
            Arguments = [mcpDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["WorkPlatform__Database__Path"] = dbPath,
                ["WorkPlatform__Owner__CrmUserName"] = "dev1",
                ["WorkPlatform__Crm__BaseUrl"] = "http://127.0.0.1:9/api/v1/",
                ["WorkPlatform__Crm__AuthMode"] = "ApiKey",
                ["WorkPlatform__Crm__ApiKey"] = "x",
                ["WorkPlatform__Crm__MaxRetryAttempts"] = "0",
                ["DOTNET_ENVIRONMENT"] = "Production",
            },
        });

        try
        {
            await using var client = await McpClient.CreateAsync(transport);
            var tools = (await client.ListToolsAsync()).Select(t => t.Name).ToHashSet();
            foreach (var expected in new[] { "get_sync_status", "get_my_tasks", "get_pending_approvals", "get_my_projects",
                         "find_projects", "get_project_status", "find_employees", "get_work_statistics",
                         "generate_work_report", "get_meal_menu" })
                Assert.Contains(expected, tools);

            var tasks = await client.CallToolAsync("get_my_tasks", new Dictionary<string, object?> { ["range"] = "overdue" });
            Assert.Equal(6, JsonOf(tasks).GetProperty("total").GetInt32());

            var status = await client.CallToolAsync("get_project_status", new Dictionary<string, object?> { ["project"] = "DA-2026-001" });
            var st = JsonOf(status);
            Assert.Equal("DA-2026-001", st.GetProperty("project").GetProperty("code").GetString());
            Assert.Contains("Không đọc được portfolio", st.GetProperty("portfolioNote").GetString());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch (IOException) { }
        }
    }
}
