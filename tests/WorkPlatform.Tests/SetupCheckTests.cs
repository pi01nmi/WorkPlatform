using Microsoft.Extensions.DependencyInjection;
using WorkPlatform.Infrastructure.Diagnostics;

namespace WorkPlatform.Tests;

public class SetupCheckTests
{
    private static async Task<IReadOnlyList<CheckResult>> RunAsync(TestHost host) =>
        await host.Services.GetRequiredService<SetupCheck>().RunAsync(default);

    [Fact]
    public async Task Healthy_configuration_has_no_failures_and_never_prints_secrets()
    {
        await using var host = await TestHost.StartAsync();
        var results = await RunAsync(host);

        // CRM test chạy ở localhost nên mục "Môi trường" báo lỗi đúng như thiết kế (cảnh báo đang trỏ CRM giả lập).
        Assert.Equal(CheckStatus.Failed, Assert.Single(results, r => r.Name == "Môi trường").Status);
        Assert.DoesNotContain(results, r => r.Status == CheckStatus.Failed && r.Name != "Môi trường");
        Assert.Contains(results, r => r.Name == "CRM: chủ máy" && r.Detail.Contains("Lê Văn Một"));
        Assert.Contains(results, r => r.Name == "CRM: danh sách dự án" && r.Detail.Contains("7 dự án"));
        Assert.Contains(results, r => r.Name == "Zalo Bot" && r.Status == CheckStatus.Ok);
        Assert.Contains(results, r => r.Name == "CRM: hộp phê duyệt" && r.Status == CheckStatus.Warning); // nhắc so với web CRM
        var all = string.Join("\n", results.Select(r => r.Detail));
        Assert.DoesNotContain("local-dev-key", all);
        Assert.DoesNotContain("fake-token", all);
    }

    [Fact]
    public async Task Wrong_key_and_missing_owner_are_reported_with_hints()
    {
        await using var host = await TestHost.StartAsync(apiKey: "wrong", extra: new() { ["Owner:CrmUserName"] = "" });
        var results = await RunAsync(host);

        var projects = Assert.Single(results, r => r.Name == "CRM: danh sách dự án");
        Assert.Equal(CheckStatus.Failed, projects.Status);
        Assert.Contains("401", projects.Detail);
        Assert.Contains(results, r => r.Name == "CRM: chủ máy" && r.Status == CheckStatus.Failed);
    }

    [Fact]
    public async Task Missing_secrets_are_failures()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: new() { ["Zalo:BotToken"] = "" });
        var results = await RunAsync(host);

        Assert.Contains(results, r => r.Name == "CRM: thông tin đăng nhập" && r.Status == CheckStatus.Failed);
        Assert.Contains(results, r => r.Name == "Zalo Bot" && r.Status == CheckStatus.Failed && r.Detail.Contains("setup-secrets"));
        Assert.DoesNotContain(results, r => r.Name == "CRM: danh sách dự án"); // không gọi CRM khi chưa có key
    }
}
