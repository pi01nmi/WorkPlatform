using Serilog;
using WorkPlatform.Infrastructure;
using WorkPlatform.Service;

// Chạy: console (dev) hoặc Windows Service (sc.exe create ...). Xem README.md.
var builder = Host.CreateApplicationBuilder(args);

// Secret (Crm:UserName + Crm:PasswordProtected, Zalo:BotToken) lấy từ User Secrets của tài khoản chạy dịch vụ hoặc biến môi trường WorkPlatform__*.
builder.Configuration.AddUserSecrets<Program>(optional: true);
builder.Configuration.AddEnvironmentVariables(prefix: "WorkPlatform__");

builder.Services.AddWindowsService(o => o.ServiceName = "WorkPlatform");
// Lệnh dòng lệnh (check/link/workflow): chỉ in kết quả, ẩn log retry/HTTP chi tiết.
var cliMode = args.Any(a => a is "check" or "link" or "workflow");
builder.Services.AddSerilog((sp, lc) =>
{
    lc.ReadFrom.Configuration(builder.Configuration);
    if (cliMode)
        lc.MinimumLevel.Override("Polly", Serilog.Events.LogEventLevel.Fatal)
          .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Fatal)
          .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Error)
          .MinimumLevel.Override("WorkPlatform", Serilog.Events.LogEventLevel.Error);
});

builder.Services.AddWorkPlatformCore(builder.Configuration);
builder.Services.AddHostedService<SyncWorker>();
builder.Services.AddHostedService<ZaloPollingWorker>();
builder.Services.AddHostedService<NotificationDispatchWorker>();
builder.Services.AddHostedService<MealReminderWorker>();
builder.Services.AddHostedService<WorkflowWorker>();

var host = builder.Build();
await host.Services.MigrateDatabaseAsync();

Console.OutputEncoding = System.Text.Encoding.UTF8;

// "WorkPlatform.Service check": kiểm tra cấu hình, kết nối CRM (chỉ đọc) và Zalo (getMe) rồi thoát. Mã thoát 1 nếu có lỗi.
if (args.Contains("check", StringComparer.OrdinalIgnoreCase))
{
    var results = await host.Services.GetRequiredService<WorkPlatform.Infrastructure.Diagnostics.SetupCheck>().RunAsync(default);
    foreach (var r in results)
        Console.WriteLine($"{r.Status switch { WorkPlatform.Infrastructure.Diagnostics.CheckStatus.Ok => "[OK]  ", WorkPlatform.Infrastructure.Diagnostics.CheckStatus.Warning => "[CHU Y]", _ => "[LOI] " }} {r.Name}: {r.Detail}");
    var failed = results.Count(r => r.Status == WorkPlatform.Infrastructure.Diagnostics.CheckStatus.Failed);
    Console.WriteLine(failed == 0 ? "\nKhông có lỗi chặn. Có thể chạy dịch vụ." : $"\n{failed} mục lỗi cần sửa trước khi chạy dịch vụ.");
    Environment.ExitCode = failed == 0 ? 0 : 1;
    return;
}

// "WorkPlatform.Service link": tạo mã liên kết Zalo mới rồi thoát.
if (args.Contains("link", StringComparer.OrdinalIgnoreCase))
{
    await using var scope = host.Services.CreateAsyncScope();
    var code = await scope.ServiceProvider.GetRequiredService<WorkPlatform.Application.Conversations.LinkingService>()
        .CreateCodeAsync(WorkPlatform.Application.Notifications.NotificationService.ZaloBotChannel, default);
    Console.WriteLine($"Mã liên kết Zalo: {code} – nhắn cho bot: /lienket {code} (hết hạn sau 10 phút)");
    return;
}

// "WorkPlatform.Service workflow": liệt kê workflow; "workflow <key>": chạy tay một workflow ngay rồi thoát.
var wfIndex = Array.FindIndex(args, a => a.Equals("workflow", StringComparison.OrdinalIgnoreCase));
if (wfIndex >= 0)
{
    await using var scope = host.Services.CreateAsyncScope();
    var sp = scope.ServiceProvider;
    var key = args.Length > wfIndex + 1 ? args[wfIndex + 1] : null;
    if (key is null)
    {
        Console.WriteLine(await sp.GetRequiredService<WorkPlatform.Application.Workflows.WorkflowStatusQuery>().FormatAsync(default));
        Console.WriteLine();
        Console.WriteLine("Chạy tay: WorkPlatform.Service workflow <key>. Key: " +
            string.Join(", ", sp.GetRequiredService<WorkPlatform.Application.Workflows.WorkflowEngine>().All.Select(w => w.Key)));
        return;
    }
    var exec = await sp.GetRequiredService<WorkPlatform.Application.Workflows.WorkflowEngine>().RunManualAsync(key, default);
    Console.WriteLine($"{exec.WorkflowKey}: {exec.Status} – {exec.Summary ?? exec.Error}");
    if (exec.NotificationsEnqueued > 0)
        Console.WriteLine("Tin đã vào hàng đợi; dịch vụ đang chạy sẽ gửi (hoặc lần chạy dịch vụ kế tiếp).");
    return;
}

await host.RunAsync();
