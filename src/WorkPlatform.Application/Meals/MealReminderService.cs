using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Domain.Notifications;

namespace WorkPlatform.Application.Meals;

public enum MealReminderOutcome
{
    Disabled, OutsideWindow, AlreadySent, NotMealDay, MenuNotReady, SkippedAlreadyRegistered, Enqueued, Failed,
}

/// <summary>
/// Nhắc thực đơn buổi sáng: trong khung [ReminderFrom, ReminderUntil] của ngày có suất ăn, khi CRM đã có ảnh thực đơn,
/// lưu ảnh trên máy và đưa một tin vào outbox. Mỗi ngày tối đa một tin (idempotency key "meal-menu:yyyy-MM-dd").
/// </summary>
public sealed class MealReminderService(
    MealQueries meals,
    IMealImageStore images,
    INotificationService notifications,
    IPlatformDbContext db,
    LocalClock clock,
    IOptions<MealOptions> options,
    ILogger<MealReminderService> logger)
{
    public const string Category = "meal-menu";

    public static string KeyFor(DateOnly date) => $"{Category}:{date:yyyy-MM-dd}";

    public async Task<MealReminderOutcome> RunOnceAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!o.MorningReminderEnabled) return MealReminderOutcome.Disabled;

        var nowLocal = TimeOnly.FromDateTime(clock.ToLocal(clock.UtcNow));
        if (nowLocal < o.ReminderFrom || nowLocal >= o.ReminderUntil) return MealReminderOutcome.OutsideWindow;

        var today = clock.Today;
        var key = KeyFor(today);
        // Kiểm tra trước để không gọi CRM mỗi chu kỳ sau khi đã nhắc (EnqueueAsync vẫn chống trùng lần nữa).
        if (await db.Notifications.AnyAsync(n => n.IdempotencyKey == key || n.IdempotencyKey.StartsWith(key + "#"), ct))
            return MealReminderOutcome.AlreadySent;

        var info = await meals.GetDayAsync(today, ct);
        if (info.IsMealDay == false) return MealReminderOutcome.NotMealDay;
        if (info.MenuError is not null) return MealReminderOutcome.Failed; // thử lại ở chu kỳ sau
        if (!info.HasMenuImage) return MealReminderOutcome.MenuNotReady;
        if (o.RemindOnlyWhenNotRegistered && info.Registration?.IsRegistered == true)
            return MealReminderOutcome.SkippedAlreadyRegistered;

        string? path = null;
        try
        {
            var image = await meals.GetImageAsync(today, ct);
            if (image is not null) path = await images.SaveAsync(today, image, ct);
        }
        catch (Exception ex) when (ex is CrmApiException or IOException or UnauthorizedAccessException)
        {
            // Vẫn nhắc kèm link CRM dù không lưu được ảnh.
            logger.LogWarning("Không lưu được ảnh thực đơn {Date}: {Message}", today, ex.Message);
        }

        var text = MealText.Format(info, today, path, o.CrmPageUrl, clock.ToLocal);
        await notifications.EnqueueAsync(new NotificationRequest(key, Category, text, NotificationPriority.Normal), ct);
        logger.LogInformation("Đã đưa nhắc thực đơn {Date} vào hàng đợi", today);
        return MealReminderOutcome.Enqueued;
    }
}
