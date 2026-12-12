using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Domain.Notifications;

namespace WorkPlatform.Application.Notifications;

/// <summary>Lấy tin đến hạn trong outbox và gửi qua Zalo Bot, có retry, dry-run và giờ yên lặng.</summary>
public sealed class NotificationDispatcher(
    IPlatformDbContext db,
    IZaloBotClient zalo,
    TimeProvider time,
    IOptions<NotificationOptions> options,
    ILogger<NotificationDispatcher> logger)
{
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];
    private static readonly TimeSpan[] BackoffHigh =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90)];

    private readonly NotificationOptions _opt = options.Value;

    // Một tiến trình, nhiều nơi gọi (worker định kỳ + gửi ngay sau khi trả lời): chỉ cho một lượt gửi chạy cùng lúc
    // để không gửi trùng cùng một tin.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Gửi tối đa <paramref name="batchSize"/> tin đến hạn. Trả số tin đã xử lý.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken ct, int batchSize = 20)
    {
        await Gate.WaitAsync(ct);
        try
        {
            return await DispatchDueCoreAsync(ct, batchSize);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<int> DispatchDueCoreAsync(CancellationToken ct, int batchSize)
    {
        var now = time.GetUtcNow();
        var candidates = await db.Notifications
            .Where(n => n.Status == NotificationStatus.Pending || n.Status == NotificationStatus.Scheduled || n.Status == NotificationStatus.RetryWaiting)
            .Where(n => (n.NotBeforeUtc == null || n.NotBeforeUtc <= now) && (n.NextAttemptAtUtc == null || n.NextAttemptAtUtc <= now))
            .OrderByDescending(n => n.Priority).ThenBy(n => n.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        var binding = await db.ChannelBindings.AsNoTracking()
            .Where(b => b.Channel == NotificationService.ZaloBotChannel && b.RevokedAtUtc == null)
            .OrderByDescending(b => b.VerifiedAtUtc).FirstOrDefaultAsync(ct);

        foreach (var n in candidates)
        {
            ct.ThrowIfCancellationRequested();
            await DispatchOneAsync(n, binding?.ChatId, ct);
        }
        return candidates.Count;
    }

    private async Task DispatchOneAsync(Notification n, string? ownerChatId, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        if (n.Priority != NotificationPriority.High && QuietUntil(now) is { } until)
        {
            n.Status = NotificationStatus.Scheduled;
            n.NotBeforeUtc = until;
            await db.SaveChangesAsync(ct);
            return;
        }

        // Chỉ gửi cho chat của chủ máy (liên kết đã xác minh), hoặc trả lời đúng chat vừa hỏi.
        var chatId = n.ChatId ?? ownerChatId;
        if (chatId is null)
        {
            n.Status = NotificationStatus.Suppressed;
            n.LastError = "Chưa liên kết Zalo";
            await db.SaveChangesAsync(ct);
            return;
        }

        var attempt = new NotificationAttempt { NotificationId = n.Id, StartedAtUtc = now };
        n.AttemptCount++;

        if (_opt.DryRun)
        {
            logger.LogInformation("[DRY-RUN] Không gửi tin {Key} ({Length} ký tự)", n.IdempotencyKey, n.Text.Length);
            n.Status = NotificationStatus.DryRun;
            attempt.Result = "DryRun";
        }
        else
        {
            n.Status = NotificationStatus.Sending;
            await db.SaveChangesAsync(ct); // ghi trạng thái trước khi gọi mạng (giảm rủi ro gửi trùng khi sập giữa chừng)
            try
            {
                var result = await zalo.SendMessageAsync(chatId, n.Text, ct);
                n.Status = NotificationStatus.Sent;
                n.SentAtUtc = time.GetUtcNow();
                n.ProviderMessageId = result.MessageId;
                n.LastError = null;
                attempt.Result = "Sent";
            }
            catch (ZaloApiException ex)
            {
                attempt.ErrorCode = ex.ErrorCode?.ToString();
                attempt.ErrorDetail = ex.Message;
                n.LastError = ex.Message;
                var schedule = n.Priority == NotificationPriority.High ? BackoffHigh : Backoff;
                var max = n.Priority == NotificationPriority.High ? _opt.MaxAttemptsHighPriority : _opt.MaxAttempts;
                if (ex.IsTransient && n.AttemptCount < max)
                {
                    n.Status = NotificationStatus.RetryWaiting;
                    n.NextAttemptAtUtc = time.GetUtcNow() + schedule[Math.Min(n.AttemptCount - 1, schedule.Length - 1)];
                    attempt.Result = "Transient";
                    logger.LogWarning("Gửi Zalo lỗi tạm thời ({Code}), thử lại lúc {Next}", ex.ErrorCode, n.NextAttemptAtUtc);
                }
                else
                {
                    n.Status = NotificationStatus.Failed;
                    attempt.Result = "Permanent";
                    logger.LogError("Gửi Zalo thất bại hẳn ({Code}): {Message}", ex.ErrorCode, ex.Message);
                }
            }
        }

        attempt.FinishedAtUtc = time.GetUtcNow();
        db.NotificationAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Nếu đang trong giờ yên lặng, trả thời điểm (UTC) kết thúc; ngược lại null.</summary>
    internal DateTimeOffset? QuietUntil(DateTimeOffset nowUtc)
    {
        if (_opt.QuietHoursStart == _opt.QuietHoursEnd) return null;
        var tz = TimeZoneInfo.FindSystemTimeZoneById(_opt.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(nowUtc, tz);
        var t = TimeOnly.FromDateTime(local.DateTime);
        var (start, end) = (_opt.QuietHoursStart, _opt.QuietHoursEnd);
        var inQuiet = start < end ? t >= start && t < end : t >= start || t < end;
        if (!inQuiet) return null;

        var endDate = DateOnly.FromDateTime(local.DateTime);
        if (start > end && t >= start) endDate = endDate.AddDays(1);
        var endLocal = endDate.ToDateTime(end);
        return new DateTimeOffset(endLocal, tz.GetUtcOffset(endLocal)).ToUniversalTime();
    }
}
