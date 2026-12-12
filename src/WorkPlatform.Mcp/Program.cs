using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkPlatform.Infrastructure;
using WorkPlatform.Mcp;

// MCP server chạy qua stdio, được Claude Desktop khởi động. Chỉ ĐỌC dữ liệu (cache SQLite và CRM).
// stdout dành riêng cho giao thức MCP: mọi log phải ghi ra stderr.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory, // Claude Desktop có thể khởi chạy từ thư mục bất kỳ
});
builder.Configuration.AddUserSecrets<Program>(optional: true);
builder.Configuration.AddEnvironmentVariables(prefix: "WorkPlatform__");

builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddWorkPlatformCore(builder.Configuration);
builder.Services.AddSingleton<ToolRunner>();
builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "workplatform-crm", Version = "0.9.0" })
    .WithStdioServerTransport()
    .WithTools<StatusTools>()
    .WithTools<WorkTools>()
    .WithTools<AutomationTools>()
    .WithTools<MealTools>();

await builder.Build().RunAsync();
