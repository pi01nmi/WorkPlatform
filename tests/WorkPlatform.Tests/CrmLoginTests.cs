using Microsoft.Extensions.DependencyInjection;
using WorkPlatform.Application.Crm;
using WorkPlatform.Infrastructure.Diagnostics;

namespace WorkPlatform.Tests;

/// <summary>Chế độ Crm:AuthMode=Login: đăng nhập bằng tài khoản CRM, tự làm mới token (FakeCrm mô phỏng /auth/login, /auth/refresh).</summary>
public class CrmLoginTests
{
    private static Dictionary<string, string?> Login(string password = "dev-password") => new()
    {
        ["Crm:AuthMode"] = "Login",
        ["Crm:UserName"] = "dev1",
        ["Crm:Password"] = password,
        ["Crm:ApiKey"] = "",
    };

    [Fact]
    public async Task Logs_in_once_and_reuses_access_token()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login());
        var crm = host.Services.GetRequiredService<ICrmClient>();

        Assert.NotEmpty(await crm.GetUsersAsync(default));
        Assert.NotEmpty(await crm.GetDepartmentsAsync(default));

        Assert.Equal(1, host.CrmAuth.LoginCount);
        Assert.Equal(0, host.CrmAuth.RefreshCount);
    }

    [Fact]
    public async Task Refreshes_when_token_is_about_to_expire()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login());
        host.CrmAuth.AccessTokenSeconds = 30; // nhỏ hơn TokenRefreshSkewSeconds (60) => luôn coi là sắp hết hạn
        var crm = host.Services.GetRequiredService<ICrmClient>();

        await crm.GetUsersAsync(default);
        await crm.GetUsersAsync(default);
        await crm.GetUsersAsync(default);

        Assert.Equal(1, host.CrmAuth.LoginCount);
        Assert.Equal(2, host.CrmAuth.RefreshCount);
    }

    [Fact]
    public async Task Revoked_token_gets_one_transparent_retry()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login());
        var crm = host.Services.GetRequiredService<ICrmClient>();
        await crm.GetUsersAsync(default);

        host.CrmAuth.RevokeAllAccessTokens();
        Assert.NotEmpty(await crm.GetUsersAsync(default));

        Assert.Equal(1, host.CrmAuth.LoginCount);
        Assert.Equal(1, host.CrmAuth.RefreshCount);
    }

    [Fact]
    public async Task Wrong_password_pauses_further_login_attempts()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login("sai-mat-khau"));
        var crm = host.Services.GetRequiredService<ICrmClient>();

        var first = await Assert.ThrowsAsync<CrmApiException>(() => crm.GetUsersAsync(default));
        var second = await Assert.ThrowsAsync<CrmApiException>(() => crm.GetUsersAsync(default));

        Assert.Equal(401, first.StatusCode);
        Assert.Equal("login_paused", second.ErrorCode);
        Assert.Equal(1, host.CrmAuth.LoginCount); // không thử lại => không làm khóa tài khoản
    }

    [Fact]
    public async Task Setup_check_reports_login_without_printing_password()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login());
        var results = await host.Services.GetRequiredService<SetupCheck>().RunAsync(default);

        Assert.Contains(results, r => r.Name == "CRM: đăng nhập" && r.Status == CheckStatus.Ok);
        Assert.Contains(results, r => r.Name == "CRM: hộp phê duyệt" && r.Status == CheckStatus.Ok);
        Assert.DoesNotContain(results, r => r.Status == CheckStatus.Failed && r.Name != "Môi trường");
        Assert.DoesNotContain("dev-password", string.Join("\n", results.Select(r => r.Detail)));
    }

    [Fact]
    public async Task Setup_check_stops_crm_calls_after_failed_login()
    {
        await using var host = await TestHost.StartAsync(apiKey: "", extra: Login("sai-mat-khau"));
        var results = await host.Services.GetRequiredService<SetupCheck>().RunAsync(default);

        var login = Assert.Single(results, r => r.Name == "CRM: đăng nhập");
        Assert.Equal(CheckStatus.Failed, login.Status);
        Assert.Contains("sai tên đăng nhập hoặc mật khẩu", login.Detail);
        Assert.DoesNotContain(results, r => r.Name == "CRM: danh sách dự án");
        Assert.Equal(1, host.CrmAuth.LoginCount);
    }
}
