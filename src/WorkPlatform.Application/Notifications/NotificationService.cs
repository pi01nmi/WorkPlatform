using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Domain.Notifications;

namespace WorkPlatform.Application.Notifications;

public sealed record NotificationRequest(
    string IdempotencyKey,
    string Category,
    string Text,
    NotificationPriority Priority = NotificationPriority.Normal,
    string? ChatId = null,
    DateTimeOffset? NotBeforeUtc = null,
    string? CorrelationId = null);

public interface INotificationService
{
    /// <summary>Đưa tin vào outbox. Gọi lại với cùng IdempotencyKey không tạo tin mới. Tin dài được chia nhiều phần.</summary>
    Task<IReadOnlyList<Guid>> EnqueueAsync(NotificationRequest request, CancellationToken ct);
}

public sealed class NotificationService(
    IPlatformDbContext db, TimeProvider time, IOptions<NotificationOptions> options, ILogger<NotificationService> logger)
    : INotificationService
{
    public const string ZaloBotChannel = "zalo-bot";

    public async Task<IReadOnlyList<Guid>> EnqueueAsync(NotificationRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.IdempotencyKey)) throw new ArgumentException("Thiếu IdempotencyKey", nameof(r));
        var parts = TextChunker.Split(r.Text, options.Value.MaxMessageLength);
        var keys = parts.Count == 1 ? [r.IdempotencyKey] : parts.Select((_, i) => $"{r.IdempotencyKey}#{i + 1}").ToList();

        var existing = await db.Notifications.Where(n => keys.Contains(n.IdempotencyKey))
            .ToDictionaryAsync(n => n.IdempotencyKey, n => n.Id, ct);
        var ids = new List<Guid>();
        var now = time.GetUtcNow();
        for (var i = 0; i < parts.Count; i++)
        {
            if (existing.TryGetValue(keys[i], out var id)) { ids.Add(id); continue; }
            var n = new Notification
            {
                IdempotencyKey = keys[i],
                Category = r.Category,
                Priority = r.Priority,
                Channel = ZaloBotChannel,
                ChatId = r.ChatId,
                Text = parts[i],
                CreatedAtUtc = now.AddTicks(i), // giữ thứ tự các phần
                NotBeforeUtc = r.NotBeforeUtc,
                CorrelationId = r.CorrelationId,
            };
            db.Notifications.Add(n);
            ids.Add(n.Id);
        }
        await db.SaveChangesAsync(ct);
        if (existing.Count > 0)
            logger.LogDebug("Bỏ qua {Count} phần tin đã có (idempotency {Key})", existing.Count, r.IdempotencyKey);
        return ids;
    }
}

public static class TextChunker
{
    /// <summary>Chia văn bản theo giới hạn ký tự, ưu tiên cắt ở xuống dòng rồi khoảng trắng.</summary>
    public static IReadOnlyList<string> Split(string text, int max)
    {
        text = text.Trim();
        if (text.Length == 0) throw new ArgumentException("Nội dung rỗng");
        var parts = new List<string>();
        while (text.Length > max)
        {
            var cut = text.LastIndexOf('\n', max - 1, max / 2);
            if (cut <= 0) cut = text.LastIndexOf(' ', max - 1, max / 2);
            if (cut <= 0) cut = max;
            parts.Add(text[..cut].TrimEnd());
            text = text[cut..].TrimStart();
        }
        if (text.Length > 0) parts.Add(text);
        return parts;
    }
}
