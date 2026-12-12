using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Meals;

namespace WorkPlatform.Infrastructure.Meals;

/// <summary>Lưu ảnh thực đơn thành file "thucdon-yyyy-MM-dd.{ext}" trong thư mục cục bộ; xóa ảnh cũ quá hạn giữ.</summary>
public sealed class FileMealImageStore(IOptions<MealOptions> options, TimeProvider time, ILogger<FileMealImageStore> logger) : IMealImageStore
{
    private const string Prefix = "thucdon-";

    public string ResolveFolder()
    {
        var configured = options.Value.ImageFolder;
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "WorkPlatform", "meals");
    }

    public async Task<string> SaveAsync(DateOnly date, CrmMealImage image, CancellationToken ct)
    {
        var folder = ResolveFolder();
        Directory.CreateDirectory(folder);
        var ext = image.ContentType.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            _ => ".img",
        };
        var path = Path.Combine(folder, $"{Prefix}{date:yyyy-MM-dd}{ext}");
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, image.Content, ct);
        File.Move(temp, path, overwrite: true);
        Cleanup(folder);
        return path;
    }

    private void Cleanup(string folder)
    {
        var keep = options.Value.KeepImagesDays;
        if (keep <= 0) return;
        var cutoff = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-keep);
        foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateOnly.TryParseExact(name[Prefix.Length..], "yyyy-MM-dd", out var d) && d < cutoff)
            {
                try { File.Delete(file); }
                catch (IOException ex) { logger.LogDebug("Không xóa được {File}: {Message}", file, ex.Message); }
            }
        }
    }
}
