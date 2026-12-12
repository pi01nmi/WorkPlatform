namespace WorkPlatform.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string Section = "Database";

    /// <summary>
    /// Đường dẫn file SQLite. Để trống: %ProgramData%\WorkPlatform\workplatform.db (Windows)
    /// hoặc /var/lib/workplatform (Linux) – dùng chung cho Service và MCP server.
    /// </summary>
    public string? Path { get; set; }

    public string ResolvePath()
    {
        if (!string.IsNullOrWhiteSpace(Path)) return Environment.ExpandEnvironmentVariables(Path);
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
        return System.IO.Path.Combine(root, "WorkPlatform", "workplatform.db");
    }
}
