using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WorkPlatform.Application.Sync;
using WorkPlatform.Domain.Sync;
using WorkPlatform.Infrastructure.Persistence;

namespace WorkPlatform.Tests;

public class CrmSyncServiceTests
{
    private static async Task<SyncRun> Run(TestHost host, Func<CrmSyncService, Task<SyncRun>> f)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await f(scope.ServiceProvider.GetRequiredService<CrmSyncService>());
    }

    private static async Task<T> Query<T>(TestHost host, Func<PlatformDbContext, Task<T>> f)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await f(scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
    }

    [Fact]
    public async Task First_sync_loads_directory_projects_and_wbs()
    {
        await using var host = await TestHost.StartAsync();

        var dir = await Run(host, s => s.SyncDirectoryAsync(default));
        var proj = await Run(host, s => s.SyncProjectsAsync(default));

        Assert.Equal(SyncStatus.Succeeded, dir.Status);
        Assert.Equal(9, dir.ItemsAdded); // 5 user + 4 phòng ban
        Assert.Equal(SyncStatus.Succeeded, proj.Status);
        Assert.Equal(7 + 35, proj.ItemsAdded); // 7 dự án + 35 WBS

        var dev1 = await Query(host, db => db.CrmUsers.SingleAsync(u => u.UserName == "dev1"));
        Assert.Equal("RND", dev1.DepartmentCode);
        Assert.Equal("R&D", dev1.Roles);
        Assert.Equal(2, await Query(host, db => db.AuditLogs.CountAsync()));
    }

    [Fact]
    public async Task Second_sync_detects_no_change_and_skips_finished_project()
    {
        await using var host = await TestHost.StartAsync();
        await Run(host, s => s.SyncProjectsAsync(default));

        var second = await Run(host, s => s.SyncProjectsAsync(default));

        Assert.Equal(SyncStatus.Succeeded, second.Status);
        Assert.Equal(0, second.ItemsAdded);
        Assert.Equal(0, second.ItemsChanged);
        Assert.Equal(0, second.ItemsRemoved);
        Assert.Equal(7 + 6 * 5, second.ItemsRead); // dự án đã xong không đọc lại WBS
    }

    [Fact]
    public async Task Detects_changed_wbs_and_removed_project()
    {
        await using var host = await TestHost.StartAsync();
        await Run(host, s => s.SyncProjectsAsync(default));

        var data = host.CrmData;
        Guid removedId;
        lock (data.Gate)
        {
            var p1 = data.Projects[0];
            var task = p1.WbsNodes.First(n => n.Status == "InProgress" && n.Type == "Task");
            p1.WbsNodes[p1.WbsNodes.IndexOf(task)] = task with { Status = "Completed" };
            removedId = data.Projects[1].Id;
            data.Projects.RemoveAt(1);
        }

        var run = await Run(host, s => s.SyncProjectsAsync(default));

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal(1, run.ItemsChanged); // 1 WBS đổi trạng thái
        Assert.Equal(1 + 5, run.ItemsRemoved); // 1 dự án + 5 WBS của nó
        var removed = await Query(host, db => db.CrmProjects.SingleAsync(p => p.CrmId == removedId));
        Assert.True(removed.IsDeleted);
        Assert.Equal(0, await Query(host, db => db.CrmWbsNodes.CountAsync(n => n.ProjectId == removedId && !n.IsDeleted)));
    }

    [Fact]
    public async Task Forbidden_users_endpoint_falls_back_to_lookup()
    {
        await using var host = await TestHost.StartAsync();
        host.CrmData.ForbidUsers = true;

        var run = await Run(host, s => s.SyncDirectoryAsync(default));

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal(9, run.ItemsAdded); // 5 user (từ /users/lookup) + 4 phòng ban
        var dev1 = await Query(host, db => db.CrmUsers.SingleAsync(u => u.UserName == "dev1"));
        Assert.Equal("RND", dev1.DepartmentCode);
        Assert.True(dev1.IsActive);
        Assert.Null(dev1.Email);
        Assert.Equal("", dev1.Roles);
    }

    [Fact]
    public async Task Empty_response_does_not_wipe_cache()
    {
        await using var host = await TestHost.StartAsync();
        await Run(host, s => s.SyncDirectoryAsync(default));
        lock (host.CrmData.Gate) host.CrmData.Users.Clear();

        var run = await Run(host, s => s.SyncDirectoryAsync(default));

        Assert.Equal(SyncStatus.PartiallySucceeded, run.Status);
        Assert.Contains(run.Errors, e => e.ErrorCode == "SuspiciousEmptyResponse");
        Assert.Equal(5, await Query(host, db => db.CrmUsers.CountAsync(u => !u.IsDeleted)));
    }

    [Fact]
    public async Task Crm_auth_failure_is_recorded_not_thrown()
    {
        await using var host = await TestHost.StartAsync(apiKey: "wrong");

        var run = await Run(host, s => s.SyncProjectsAsync(default));

        Assert.Equal(SyncStatus.Failed, run.Status);
        var error = Assert.Single(run.Errors);
        Assert.Equal(401, error.HttpStatus);
        Assert.Equal("/projects", error.Endpoint);
        var saved = await Query(host, db => db.SyncRuns.Include(r => r.Errors).SingleAsync());
        Assert.Equal(SyncStatus.Failed, saved.Status);
        Assert.NotNull(saved.FinishedAtUtc);
    }

    [Fact]
    public async Task Marks_overdue_tasks_and_keeps_execution_status_separate_from_registration_status()
    {
        await using var host = await TestHost.StartAsync();
        await Run(host, s => s.SyncProjectsAsync(default));

        var overdue = await Query(host, db => db.CrmWbsNodes.CountAsync(n => n.FirstSeenOverdueAtUtc != null));
        Assert.Equal(6, overdue); // "Thiết kế giải pháp" của 6 dự án đang chạy

        var projects = await Query(host, db => db.CrmProjects.ToListAsync());
        Assert.All(projects, p => Assert.Equal("Completed", p.RegistrationStatus));
        Assert.Equal(6, projects.Count(p => p.IsRunning));

        await using var scope = host.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<SyncStatusQuery>().GetAsync(default);
        Assert.Equal(6, status.Cache.RunningProjects);
        Assert.Equal(18, status.Cache.OpenWbsTasks);
        Assert.Contains(status.LastRuns, r => r.Kind == "projects" && r.Status == SyncStatus.Succeeded);
    }
}
