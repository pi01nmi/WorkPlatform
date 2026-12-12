using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Crm;
using WorkPlatform.Infrastructure.Crm;

namespace WorkPlatform.Tests;

public class CrmApiClientTests
{
    [Fact]
    public async Task Client_keeps_working_after_handler_pipeline_is_rebuilt()
    {
        // IHttpClientFactory dựng lại chuỗi handler khi hết HandlerLifetime; handler singleton sẽ lỗi "InnerHandler must be null".
        await using var host = await TestHost.StartAsync(configure: s =>
            s.Configure<Microsoft.Extensions.Http.HttpClientFactoryOptions>(nameof(ICrmClient),
                o => o.HandlerLifetime = TimeSpan.FromSeconds(1)));

        Assert.NotEmpty(await host.Services.GetRequiredService<ICrmClient>().GetUserLookupAsync(default));
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.NotEmpty(await host.Services.GetRequiredService<ICrmClient>().GetUserLookupAsync(default));
    }

    [Fact]
    public async Task Reads_users_departments_and_lookup_with_api_key()
    {
        await using var host = await TestHost.StartAsync();
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var users = await crm.GetUsersAsync(default);
        var lookup = await crm.GetUserLookupAsync(default);
        var depts = await crm.GetDepartmentsAsync(default);

        Assert.Equal(5, users.Count);
        Assert.All(users, u => Assert.NotEqual(Guid.Empty, u.Id));
        Assert.Contains(lookup, l => l.DepartmentCode == "RND");
        Assert.Equal(4, depts.Count);
    }

    [Fact]
    public async Task Pages_through_all_projects()
    {
        await using var host = await TestHost.StartAsync();
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var all = await crm.GetAllProjectsAsync(pageSize: 3, default);

        Assert.Equal(7, all.Count);
        Assert.Equal(7, all.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public async Task Project_detail_maps_wbs_nodes_and_dates()
    {
        await using var host = await TestHost.StartAsync();
        var crm = host.Services.GetRequiredService<ICrmClient>();
        var first = (await crm.GetProjectsPageAsync(1, 1, default)).Items.Single();

        var detail = await crm.GetProjectAsync(first.Id, default);

        Assert.Equal("Running", detail.Summary1ProjectStatus);
        Assert.Equal(5, detail.WbsNodes!.Count);
        Assert.All(detail.WbsNodes, n => Assert.NotNull(n.PlannedEnd));
        Assert.Contains(detail.WbsNodes, n => n.AssigneeIds!.Count == 2);
    }

    [Fact]
    public async Task Wrong_key_gives_401_crm_exception()
    {
        await using var host = await TestHost.StartAsync(apiKey: "wrong");
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var ex = await Assert.ThrowsAsync<CrmApiException>(() => crm.GetUsersAsync(default));

        Assert.Equal(401, ex.StatusCode);
        Assert.Equal("/users", ex.Endpoint);
    }

    [Fact]
    public async Task Retries_transient_503_then_succeeds()
    {
        await using var host = await TestHost.StartAsync(failFirstRequests: 2);
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var users = await crm.GetUsersAsync(default);

        Assert.Equal(5, users.Count);
    }

    [Fact]
    public async Task Gives_up_after_max_retries()
    {
        await using var host = await TestHost.StartAsync(failFirstRequests: 10,
            extra: new() { ["Crm:MaxRetryAttempts"] = "2" });
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var ex = await Assert.ThrowsAsync<CrmApiException>(() => crm.GetUsersAsync(default));

        Assert.Equal(503, ex.StatusCode);
    }

    [Fact]
    public async Task Missing_api_key_fails_fast_with_setup_hint()
    {
        await using var host = await TestHost.StartAsync(apiKey: "");
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => crm.GetUsersAsync(default));

        Assert.Contains("Crm:ApiKey", ex.Message);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Read_only_guard_blocks_write_methods(string method)
    {
        using var invoker = new HttpMessageInvoker(new ReadOnlyGuardHandler { InnerHandler = new NeverCalledHandler() });
        var request = new HttpRequestMessage(new HttpMethod(method), "http://crm.test/api/v1/approval-tasks/x/approve");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => invoker.SendAsync(request, default));

        Assert.Contains("chỉ được phép đọc", ex.Message);
    }

    [Fact]
    public async Task Api_key_is_sent_in_configured_header_and_bearer_mode_works()
    {
        var capture = new CaptureHandler();
        var options = new CrmOptions { ApiKey = "k-123", ApiKeyHeaderName = "X-Custom-Key" };
        using var invoker = new HttpMessageInvoker(new CrmAuthHandler(new StaticMonitor(options)) { InnerHandler = capture });

        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://crm.test/x"), default);
        Assert.Equal("k-123", capture.Last!.Headers.GetValues("X-Custom-Key").Single());

        options.AuthMode = CrmAuthMode.Bearer;
        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://crm.test/x"), default);
        Assert.Equal("Bearer", capture.Last!.Headers.Authorization!.Scheme);
    }

    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            throw new Xunit.Sdk.XunitException("Request ghi không được phép đi tới mạng.");
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Last = r;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private sealed class StaticMonitor(CrmOptions value) : IOptionsMonitor<CrmOptions>
    {
        public CrmOptions CurrentValue => value;
        public CrmOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CrmOptions, string?> listener) => null;
    }
}
