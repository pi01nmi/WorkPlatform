using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkPlatform.FakeCrm;
using WorkPlatform.FakeZalo;
using WorkPlatform.Infrastructure;

namespace WorkPlatform.Tests;

/// <summary>Dựng CRM giả lập (in-memory) + DI của nền tảng với SQLite file tạm.</summary>
public sealed class TestHost : IAsyncDisposable
{
    private readonly WebApplicationFactory<FakeCrmData> _crm;
    private readonly WebApplicationFactory<FakeZaloState> _zalo;
    private readonly string _dbPath;
    public ServiceProvider Services { get; }
    public FakeCrmData CrmData => _crm.Services.GetRequiredService<FakeCrmData>();
    public FakeZaloState Zalo => _zalo.Services.GetRequiredService<FakeZaloState>();
    public FakeAuthState CrmAuth => _crm.Services.GetRequiredService<FakeAuthState>();

    private TestHost(WebApplicationFactory<FakeCrmData> crm, WebApplicationFactory<FakeZaloState> zalo, ServiceProvider services, string dbPath)
    {
        _crm = crm; _zalo = zalo; Services = services; _dbPath = dbPath;
    }

    public static async Task<TestHost> StartAsync(string apiKey = "local-dev-key", int failFirstRequests = 0,
        Dictionary<string, string?>? extra = null, Action<IServiceCollection>? configure = null)
    {
        var crm = new WebApplicationFactory<FakeCrmData>().WithWebHostBuilder(b =>
            b.UseSetting("FakeCrm:FailFirstRequests", failFirstRequests.ToString()));
        _ = crm.Server; // khởi động
        var zalo = new WebApplicationFactory<FakeZaloState>();
        _ = zalo.Server;

        var dbPath = Path.Combine(Path.GetTempPath(), $"wp-test-{Guid.NewGuid():N}.db");
        var settings = new Dictionary<string, string?>
        {
            ["Crm:BaseUrl"] = "http://localhost/api/v1/",
            ["Crm:ApiKey"] = apiKey,
            ["Crm:RetryBaseDelayMilliseconds"] = "1",
            ["Crm:MaxRequestsPerSecond"] = "100",
            ["Database:Path"] = dbPath,
            ["Sync:ProjectPageSize"] = "10",
            ["Zalo:BaseUrl"] = "http://localhost/",
            ["Zalo:BotToken"] = "123456:fake-token",
            ["Zalo:PollTimeoutSeconds"] = "5",
            ["Owner:CrmUserName"] = "dev1",
            ["Notifications:QuietHoursStart"] = "00:00",
            ["Notifications:QuietHoursEnd"] = "00:00", // tắt giờ yên lặng trong test
            ["Reports:OutputFolder"] = Path.Combine(Path.GetTempPath(), $"wp-reports-{Guid.NewGuid():N}"),
            ["Meals:ImageFolder"] = Path.Combine(Path.GetTempPath(), $"wp-meals-{Guid.NewGuid():N}"),
        };
        foreach (var kv in extra ?? []) settings[kv.Key] = kv.Value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var collection = new ServiceCollection()
            .AddLogging(l => l.SetMinimumLevel(LogLevel.Warning))
            .AddWorkPlatformCore(config, _ => crm.Server.CreateHandler(), _ => zalo.Server.CreateHandler());
        configure?.Invoke(collection);
        var services = collection.BuildServiceProvider();
        await services.MigrateDatabaseAsync();
        return new TestHost(crm, zalo, services, dbPath);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await _crm.DisposeAsync();
        await _zalo.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch (IOException) { }
    }
}
