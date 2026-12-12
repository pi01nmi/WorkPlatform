using Microsoft.Extensions.Options;
using WorkPlatform.Application.Sync;

namespace WorkPlatform.Application.Common;

/// <summary>Giờ địa phương của người dùng (mặc định Asia/Ho_Chi_Minh). CRM lưu UTC.</summary>
public sealed class LocalClock(TimeProvider time, IOptions<SyncOptions> sync)
{
    private readonly TimeZoneInfo _tz = TimeZoneInfo.FindSystemTimeZoneById(sync.Value.TimeZoneId);

    public DateTimeOffset UtcNow => time.GetUtcNow();
    public DateTime ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, _tz).DateTime;
    public DateOnly Today => DateOnly.FromDateTime(ToLocal(UtcNow));
    public DateTime NowLocal => ToLocal(UtcNow);

    /// <summary>Đổi giờ địa phương (không kèm offset) sang UTC.</summary>
    public DateTimeOffset ToUtc(DateTime local) =>
        new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _tz), TimeSpan.Zero);

    /// <summary>Thứ Hai của tuần chứa ngày <paramref name="d"/>.</summary>
    public static DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
}
