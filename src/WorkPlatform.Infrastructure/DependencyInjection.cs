using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Conversations;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Owner;
using WorkPlatform.Application.Sync;
using WorkPlatform.Application.Tasks;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Infrastructure.Zalo;
using WorkPlatform.Infrastructure.Reports;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Projects;
using WorkPlatform.Application.Reports;
using WorkPlatform.Application.Meals;
using WorkPlatform.Application.Workflows;
using WorkPlatform.Infrastructure.Crm;
using WorkPlatform.Infrastructure.Meals;
using WorkPlatform.Infrastructure.Persistence;

namespace WorkPlatform.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Đăng ký DB (SQLite), CRM connector và các use case đồng bộ.</summary>
    /// <param name="primaryHandlerFactory">Chỉ dùng trong test để thay HttpClientHandler thật.</param>
    public static IServiceCollection AddWorkPlatformCore(this IServiceCollection services, IConfiguration config,
        Func<IServiceProvider, HttpMessageHandler>? primaryHandlerFactory = null,
        Func<IServiceProvider, HttpMessageHandler>? zaloHandlerFactory = null)
    {
        services.AddSingleton(TimeProvider.System);

        services.AddOptions<DatabaseOptions>().Bind(config.GetSection(DatabaseOptions.Section));
        services.AddDbContext<PlatformDbContext>((sp, o) =>
        {
            var path = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ResolvePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            o.UseSqlite($"Data Source={path};Cache=Shared");
        });
        services.AddScoped<IPlatformDbContext>(sp => sp.GetRequiredService<PlatformDbContext>());

        services.AddOptions<CrmOptions>().Bind(config.GetSection(CrmOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<SyncOptions>().Bind(config.GetSection(SyncOptions.Section)).ValidateDataAnnotations().ValidateOnStart();

        services.AddTransient<ReadOnlyGuardHandler>();
        services.AddTransient<CrmAuthHandler>();
        services.AddSingleton<CrmTokenProvider>();

        // Client riêng cho auth/login + auth/refresh (POST). Không qua ReadOnlyGuard/retry: không thử lại đăng nhập sai.
        var authHttp = services.AddHttpClient(CrmTokenProvider.HttpClientName, (sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<CrmOptions>>().Value;
            c.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            c.DefaultRequestHeaders.UserAgent.ParseAdd("WorkPlatform/0.1");
            c.Timeout = TimeSpan.FromSeconds(o.TotalTimeoutSeconds);
        });
        if (primaryHandlerFactory is not null)
            authHttp.ConfigurePrimaryHttpMessageHandler(primaryHandlerFactory);
        // Handler phải là transient (IHttpClientFactory gắn InnerHandler mỗi lần dựng lại chuỗi handler);
        // trạng thái giới hạn tốc độ nằm ở CrmRateLimiter singleton.
        services.AddSingleton<CrmRateLimiter>();
        services.AddTransient<CrmRateLimitHandler>();

        var http = services.AddHttpClient<ICrmClient, CrmApiClient>((sp, c) =>
            {
                var o = sp.GetRequiredService<IOptions<CrmOptions>>().Value;
                c.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
                c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                c.DefaultRequestHeaders.UserAgent.ParseAdd("WorkPlatform/0.1");
                c.Timeout = Timeout.InfiniteTimeSpan; // timeout do pipeline resilience quản lý
            })
            .AddHttpMessageHandler<ReadOnlyGuardHandler>()
            .AddHttpMessageHandler<CrmAuthHandler>();

        http.AddResilienceHandler("crm", (pipeline, ctx) =>
        {
            var o = ctx.ServiceProvider.GetRequiredService<IOptions<CrmOptions>>().Value;
            pipeline.AddTimeout(TimeSpan.FromSeconds(o.TotalTimeoutSeconds));
            if (o.MaxRetryAttempts > 0)
            {
                // Mặc định xử lý: 5xx, 408, 429, lỗi mạng, timeout từng lần thử.
                pipeline.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = o.MaxRetryAttempts,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = TimeSpan.FromMilliseconds(o.RetryBaseDelayMilliseconds),
                });
            }
            pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                MinimumThroughput = 10,
                SamplingDuration = TimeSpan.FromSeconds(60),
                BreakDuration = TimeSpan.FromSeconds(60),
            });
            pipeline.AddTimeout(TimeSpan.FromSeconds(o.AttemptTimeoutSeconds));
        });
        http.AddHttpMessageHandler<CrmRateLimitHandler>();

        if (primaryHandlerFactory is not null)
            http.ConfigurePrimaryHttpMessageHandler(primaryHandlerFactory);

        services.AddScoped<CrmSyncService>();
        services.AddScoped<SyncStatusQuery>();
        services.AddScoped<TaskQueries>();

        // ---- Zalo Bot + thông báo (Phase 7) ----
        services.AddOptions<OwnerOptions>().Bind(config.GetSection(OwnerOptions.Section));
        services.AddOptions<ZaloOptions>().Bind(config.GetSection(ZaloOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<NotificationOptions>().Bind(config.GetSection(NotificationOptions.Section)).ValidateDataAnnotations().ValidateOnStart();

        var zalo = services.AddHttpClient<IZaloBotClient, ZaloBotClient>((sp, c) =>
            {
                var o = sp.GetRequiredService<IOptions<ZaloOptions>>().Value;
                c.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
                c.Timeout = Timeout.InfiniteTimeSpan; // client tự đặt timeout theo từng lệnh
            })
            .RemoveAllLoggers(); // URL chứa token ⇒ tắt log mặc định của HttpClient
        // Không gắn retry tự động cho Zalo: retry do outbox quản lý để tránh gửi trùng.
        if (zaloHandlerFactory is not null) zalo.ConfigurePrimaryHttpMessageHandler(zaloHandlerFactory);

        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<LinkingService>();
        services.AddScoped<CommandHandler>();
        services.AddScoped<IncomingMessageProcessor>();

        // ---- Công việc, phê duyệt, báo cáo (Phase 8) ----
        services.AddSingleton<LocalClock>();
        services.AddScoped<OwnerResolver>();
        services.AddScoped<ApprovalQueries>();
        services.AddScoped<ProjectQueries>();
        services.AddScoped<ReportService>();
        services.AddOptions<ReportOptions>().Bind(config.GetSection(ReportOptions.Section));
        services.AddScoped<IReportExporter, ExcelReportExporter>();

        // ---- Suất ăn: thực đơn dạng ảnh, nhắc buổi sáng ----
        services.AddOptions<MealOptions>().Bind(config.GetSection(MealOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<MealQueries>();
        services.AddScoped<IMealImageStore, FileMealImageStore>();
        services.AddScoped<MealReminderService>();

        // Phase 10: workflow tự động (lịch + phát hiện thay đổi sau đồng bộ)
        services.AddOptions<WorkflowOptions>().Bind(config.GetSection(WorkflowOptions.Section))
            .PostConfigure(o => o.ApplyDefaults()).ValidateDataAnnotations()
            .Validate(o => o.SchedulesAreValid(), "Workflows: giờ phải dạng HH:mm, ngày là Mon..Sun.").ValidateOnStart();
        services.AddScoped<IWorkflow, MorningDigestWorkflow>();
        services.AddScoped<IWorkflow, CrmChangesWorkflow>();
        services.AddScoped<IWorkflow, DueSoonWorkflow>();
        services.AddScoped<IWorkflow, ApprovalReminderWorkflow>();
        services.AddScoped<IWorkflow, WeeklyReportWorkflow>();
        services.AddScoped<WorkflowEngine>();
        services.AddScoped<WorkflowStatusQuery>();
        services.AddTransient<Diagnostics.SetupCheck>();
        return services;
    }

    /// <summary>Tạo/cập nhật schema SQLite theo migrations.</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider sp, CancellationToken ct = default)
    {
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await db.Database.MigrateAsync(ct);
    }
}
