using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Infrastructure.Crm;
using WorkPlatform.Infrastructure.Persistence;
using WorkPlatform.Infrastructure.Reports;
using WorkPlatform.Infrastructure.Zalo;

namespace WorkPlatform.Infrastructure.Diagnostics;

public enum CheckStatus { Ok, Warning, Failed }

public sealed record CheckResult(CheckStatus Status, string Name, string Detail);

/// <summary>
/// Kiểm tra cấu hình trước khi chạy thật ("WorkPlatform.Service check"). Chỉ GỌI ĐỌC CRM (GET) và getMe của Zalo,
/// không gửi tin, không ghi CRM. Không in secret: chỉ nói đã đặt hay chưa.
/// </summary>
public sealed class SetupCheck(IServiceProvider sp)
{
    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken ct)
    {
        var results = new List<CheckResult>();
        async Task Check(string name, Func<Task<CheckResult>> f)
        {
            try { results.Add(await f()); }
            catch (CrmApiException ex) { results.Add(new(CheckStatus.Failed, name, CrmHint(ex))); }
            catch (ZaloApiException ex) { results.Add(new(CheckStatus.Failed, name, $"Zalo trả lỗi {ex.ErrorCode}: {ex.Message}")); }
            catch (Exception ex) { results.Add(new(CheckStatus.Failed, name, $"{ex.GetType().Name}: {ex.Message}")); }
        }

        await using var scope = sp.CreateAsyncScope();
        var s = scope.ServiceProvider;
        var crmOpt = s.GetRequiredService<IOptions<CrmOptions>>().Value;
        var zaloOpt = s.GetRequiredService<IOptions<ZaloOptions>>().Value;
        var ownerName = s.GetRequiredService<IOptions<OwnerOptions>>().Value.CrmUserName;
        var crm = s.GetRequiredService<ICrmClient>();
        var clock = s.GetRequiredService<LocalClock>();

        await Check("Cơ sở dữ liệu", async () =>
        {
            var db = s.GetRequiredService<PlatformDbContext>();
            var path = s.GetRequiredService<IOptions<DatabaseOptions>>().Value.ResolvePath();
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).Count();
            return await db.Database.CanConnectAsync(ct)
                ? new(pending == 0 ? CheckStatus.Ok : CheckStatus.Warning, "Cơ sở dữ liệu",
                    pending == 0 ? path : $"{path} – còn {pending} migration chưa áp dụng (dịch vụ tự áp dụng khi chạy)")
                : new(CheckStatus.Failed, "Cơ sở dữ liệu", $"Không mở được {path}");
        });

        await Check("Thư mục báo cáo", () =>
        {
            var folder = s.GetRequiredService<IOptions<ReportOptions>>().Value.ResolveFolder();
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return Task.FromResult(new CheckResult(CheckStatus.Ok, "Thư mục báo cáo", folder));
        });

        var env = s.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName ?? "?";
        var crmHost = Uri.TryCreate(crmOpt.BaseUrl, UriKind.Absolute, out var u) ? u.Host : crmOpt.BaseUrl;
        var fake = crmHost is "localhost" or "127.0.0.1";
        results.Add(new(fake ? CheckStatus.Failed : CheckStatus.Ok, "Môi trường",
            fake ? $"{env}: CRM đang trỏ tới máy giả lập {crmOpt.BaseUrl}. Chạy với DOTNET_ENVIRONMENT=Production (check.cmd đã tự đặt)."
                 : $"{env}, CRM: {crmOpt.BaseUrl}"));

        var (hasKey, credDetail) = DescribeCredential(crmOpt);
        results.Add(new(hasKey ? CheckStatus.Ok : CheckStatus.Failed, "CRM: thông tin đăng nhập", credDetail));

        if (hasKey && crmOpt.AuthMode == CrmAuthMode.Login)
        {
            var before = results.Count;
            await Check("CRM: đăng nhập", async () =>
            {
                var tokens = s.GetRequiredService<CrmTokenProvider>();
                await tokens.GetAccessTokenAsync(ct);
                return new(CheckStatus.Ok, "CRM: đăng nhập", $"thành công{(tokens.SignedInAs is { } who ? $" – {who}" : "")}");
            });
            // Đăng nhập lỗi thì bỏ qua các bước gọi CRM sau (tránh thử đăng nhập lặp lại).
            if (results[before].Status == CheckStatus.Failed) hasKey = false;
        }

        if (hasKey)
        {
            await Check("CRM: danh sách dự án", async () =>
            {
                var page = await crm.GetProjectsPageAsync(1, 1, ct);
                return new(page.Total > 0 ? CheckStatus.Ok : CheckStatus.Warning, "CRM: danh sách dự án",
                    page.Total > 0 ? $"đọc được, {page.Total} dự án trong phạm vi quyền" : "đọc được nhưng 0 dự án – kiểm tra phạm vi quyền của key");
            });

            await Check("CRM: chủ máy", async () =>
            {
                if (string.IsNullOrWhiteSpace(ownerName))
                    return new(CheckStatus.Failed, "CRM: chủ máy", "chưa đặt Owner:CrmUserName");
                var users = await crm.GetUserLookupAsync(ct);
                var me = users.FirstOrDefault(u => string.Equals(u.UserName, ownerName, StringComparison.OrdinalIgnoreCase));
                return me is null
                    ? new(CheckStatus.Failed, "CRM: chủ máy", $"không thấy tên đăng nhập '{ownerName}' trong danh bạ CRM")
                    : new(CheckStatus.Ok, "CRM: chủ máy", $"{me.FullName} ({me.UserName})");
            });

            await Check("CRM: hộp phê duyệt", async () =>
            {
                var inbox = await crm.GetApprovalInboxAsync(1, 1, ct);
                return crmOpt.AuthMode == CrmAuthMode.Login
                    ? new(CheckStatus.Ok, "CRM: hộp phê duyệt", $"đọc được, {inbox.Total} nhóm đang chờ (của tài khoản {crmOpt.UserName})")
                    : new(CheckStatus.Warning, "CRM: hộp phê duyệt",
                        $"đọc được, {inbox.Total} nhóm đang chờ. Hãy so với hộp phê duyệt trên web CRM: nếu khác, key không gắn với tài khoản của anh và /choduyet sẽ sai.");
            });

            await Check("CRM: portfolio dự án", async () =>
            {
                var pf = await crm.GetPortfolioAsync(ct);
                return new(CheckStatus.Ok, "CRM: portfolio dự án", $"đọc được, {pf.Items.Count} dự án ({pf.Items.Count(i => i.Mine)} đánh dấu của tôi)");
            });

            await Check("CRM: suất ăn", async () =>
            {
                var today = clock.Today;
                var menus = await crm.GetMealMenusAsync(today, today.AddDays(6), ct);
                return new(CheckStatus.Ok, "CRM: suất ăn", $"đọc được, {menus.Count(m => m.HasImage)} ngày có ảnh thực đơn trong 7 ngày tới");
            });
        }

        var hasToken = !string.IsNullOrWhiteSpace(zaloOpt.BotToken);
        if (!zaloOpt.Enabled)
            results.Add(new(CheckStatus.Warning, "Zalo Bot", "đang tắt (Zalo:Enabled=false)"));
        else if (!hasToken)
            results.Add(new(CheckStatus.Failed, "Zalo Bot", "chưa đặt Zalo:BotToken (chạy setup-secrets.cmd)"));
        else
            await Check("Zalo Bot", async () =>
            {
                var me = await s.GetRequiredService<IZaloBotClient>().GetMeAsync(ct);
                return new(CheckStatus.Ok, "Zalo Bot", $"token hợp lệ, bot: {me.AccountName ?? me.Id}");
            });

        var notif = s.GetRequiredService<IOptions<NotificationOptions>>().Value;
        results.Add(new(notif.DryRun ? CheckStatus.Warning : CheckStatus.Ok, "Gửi tin",
            notif.DryRun ? "CHẠY THỬ (Notifications:DryRun=true): không gửi tin thật, chỉ ghi log"
                         : $"gửi thật, giờ yên lặng {notif.QuietHoursStart:HH\\:mm}–{notif.QuietHoursEnd:HH\\:mm}"));
        return results;
    }

    private static (bool Ok, string Detail) DescribeCredential(CrmOptions o)
    {
        switch (o.AuthMode)
        {
            case CrmAuthMode.Login:
                var hasUser = !string.IsNullOrWhiteSpace(o.UserName);
                var hasPassword = !string.IsNullOrWhiteSpace(o.PasswordProtected) || !string.IsNullOrEmpty(o.Password);
                return hasUser && hasPassword
                    ? (true, $"đăng nhập bằng tài khoản {o.UserName}, mật khẩu {(string.IsNullOrWhiteSpace(o.PasswordProtected) ? "dạng thường (chỉ dùng thử)" : "đã mã hóa DPAPI")} – {o.BaseUrl}")
                    : (false, $"thiếu {(hasUser ? "" : "Crm:UserName ")}{(hasPassword ? "" : "mật khẩu ")}(chạy setup-secrets.cmd)".Replace("  ", " "));
            case CrmAuthMode.None:
                return (true, $"không xác thực – {o.BaseUrl}");
            default:
                return string.IsNullOrWhiteSpace(o.ApiKey)
                    ? (false, "chưa đặt Crm:ApiKey (chạy setup-secrets.cmd)")
                    : (true, $"đã đặt (kiểu {o.AuthMode}{(o.AuthMode == CrmAuthMode.ApiKey ? $", header {o.ApiKeyHeaderName}" : "")}) – {o.BaseUrl}");
        }
    }

    private static string CrmHint(CrmApiException ex) => ex.Endpoint.StartsWith("auth/", StringComparison.Ordinal)
        ? ex.ErrorCode switch
        {
            "login_paused" => ex.Message,
            "login_rate_limited" => "CRM đang chặn đăng nhập tạm thời do thử quá nhiều lần. Chờ 15–30 phút rồi chạy lại.",
            _ when ex.StatusCode is 400 or 401 => $"sai tên đăng nhập hoặc mật khẩu CRM ({ex.ErrorCode}). Chạy lại setup-secrets.cmd. Không thử liên tục để tránh khóa tài khoản.",
            _ when ex.StatusCode is 403 or 423 => $"tài khoản bị khóa hoặc không được phép đăng nhập ({ex.ErrorCode})",
            _ => $"{ex.ErrorCode}{(ex.StatusCode is { } c ? $" (HTTP {c})" : "")}: {ex.Message}",
        }
        : ex.StatusCode switch
    {
        401 => $"401 Unauthorized – credential sai/hết hạn hoặc sai kiểu xác thực ({ex.Endpoint}). CRM không có API key: dùng Crm:AuthMode=Login",
        403 => $"403 Forbidden – key không có quyền đọc {ex.Endpoint}",
        404 => $"404 – endpoint {ex.Endpoint} không tồn tại với key này (API quan sát được, có thể đã đổi)",
        _ => $"{ex.ErrorCode}{(ex.StatusCode is { } c ? $" (HTTP {c})" : "")}: {ex.Message}",
    };
}
