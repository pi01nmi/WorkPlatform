using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace WorkPlatform.Application.Workflows;

/// <summary>Cấu hình mục "Workflows". Giờ là giờ Việt Nam (Sync:TimeZoneId). Ngày: Mon, Tue, Wed, Thu, Fri, Sat, Sun.</summary>
public sealed class WorkflowOptions
{
    public const string Section = "Workflows";

    public bool Enabled { get; set; } = true;
    /// <summary>Chu kỳ kiểm tra lịch (giây).</summary>
    [Range(10, 3600)] public int CheckIntervalSeconds { get; set; } = 60;
    /// <summary>Máy mở muộn: vẫn chạy bù mốc lịch đã qua trong khoảng này (phút). Quá thì bỏ qua mốc đó.</summary>
    [Range(0, 1440)] public int CatchUpMinutes { get; set; } = 120;
    /// <summary>Workflow đọc cache chỉ chạy khi lần đồng bộ dự án gần nhất không cũ hơn (phút); nếu cũ thì chờ đồng bộ.</summary>
    [Range(5, 1440)] public int MaxDataAgeMinutes { get; set; } = 60;
    [Range(1, 10)] public int MaxAttempts { get; set; } = 3;
    [Range(1, 120)] public int RetryDelayMinutes { get; set; } = 5;
    [Range(1, 60)] public int ExecutionTimeoutMinutes { get; set; } = 5;

    public ScheduleOptions MorningDigest { get; set; } = new();
    public DueSoonOptions DueSoon { get; set; } = new();
    public ApprovalReminderOptions ApprovalReminder { get; set; } = new();
    public WeeklyReportOptions WeeklyReport { get; set; } = new();
    public CrmChangesOptions CrmChanges { get; set; } = new();

    private static readonly string[] MonToSat = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary>
    /// Giá trị mặc định chỉ áp khi cấu hình để trống. (Không gán sẵn mảng trong khởi tạo vì ConfigurationBinder
    /// nối thêm phần tử vào mảng có sẵn, khiến người dùng không bỏ được ngày/giờ mặc định.)
    /// </summary>
    public void ApplyDefaults()
    {
        Fill(MorningDigest, ["07:45"], MonToSat);
        Fill(DueSoon, ["08:00"], MonToSat);
        Fill(ApprovalReminder, ["09:00", "14:00"], ["Mon", "Tue", "Wed", "Thu", "Fri"]);
        Fill(WeeklyReport, ["17:00"], ["Fri"]);
    }

    public bool SchedulesAreValid()
    {
        try
        {
            foreach (var s in new ScheduleOptions[] { MorningDigest, DueSoon, ApprovalReminder, WeeklyReport })
            {
                _ = s.ParsedTimes();
                _ = s.ParsedDays();
            }
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void Fill(ScheduleOptions s, string[] times, string[] days)
    {
        if (s.Times is not { Length: > 0 }) s.Times = times;
        if (s.Days is not { Length: > 0 }) s.Days = days;
    }
}

public class ScheduleOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Các mốc giờ trong ngày, dạng HH:mm.</summary>
    public string[] Times { get; set; } = [];
    public string[] Days { get; set; } = [];

    public IReadOnlyList<TimeOnly> ParsedTimes() =>
        Times.Select(t => TimeOnly.TryParseExact(t.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v)
                ? v : throw new FormatException($"Giờ không hợp lệ trong cấu hình Workflows: '{t}' (cần HH:mm)."))
            .Distinct().Order().ToList();

    public IReadOnlySet<DayOfWeek> ParsedDays() => Days.Select(ParseDay).ToHashSet();

    private static DayOfWeek ParseDay(string d) => d.Trim().ToLowerInvariant() switch
    {
        "mon" or "monday" or "t2" => DayOfWeek.Monday,
        "tue" or "tuesday" or "t3" => DayOfWeek.Tuesday,
        "wed" or "wednesday" or "t4" => DayOfWeek.Wednesday,
        "thu" or "thursday" or "t5" => DayOfWeek.Thursday,
        "fri" or "friday" or "t6" => DayOfWeek.Friday,
        "sat" or "saturday" or "t7" => DayOfWeek.Saturday,
        "sun" or "sunday" or "cn" => DayOfWeek.Sunday,
        _ => throw new FormatException($"Ngày không hợp lệ trong cấu hình Workflows: '{d}'."),
    };

    /// <summary>Các mốc (giờ địa phương) đã đến hạn trong cửa sổ (now - catchUp, now].</summary>
    public IReadOnlyList<DateTime> DueSlots(DateTime nowLocal, TimeSpan catchUp)
    {
        var times = ParsedTimes();
        var days = ParsedDays();
        var from = nowLocal - catchUp;
        var result = new List<DateTime>();
        for (var day = DateOnly.FromDateTime(from); day <= DateOnly.FromDateTime(nowLocal); day = day.AddDays(1))
        {
            if (!days.Contains(day.DayOfWeek)) continue;
            foreach (var t in times)
            {
                var slot = day.ToDateTime(t);
                if (slot <= nowLocal && slot > from) result.Add(slot);
            }
        }
        return result;
    }

    public string Describe()
    {
        var days = ParsedDays();
        var dayText = days.Count == 7 ? "hằng ngày" : string.Join(", ", Enum.GetValues<DayOfWeek>()
            .Skip(1).Append(DayOfWeek.Sunday).Where(days.Contains).Select(d => d == DayOfWeek.Sunday ? "CN" : $"T{(int)d + 1}"));
        return $"{string.Join(", ", ParsedTimes().Select(t => t.ToString("HH:mm")))} ({dayText})";
    }
}

public sealed class DueSoonOptions : ScheduleOptions
{
    [Range(1, 14)] public int DaysAhead { get; set; } = 2;
}

public sealed class ApprovalReminderOptions : ScheduleOptions
{
    /// <summary>Chỉ nhắc yêu cầu đã chờ lâu hơn số giờ này.</summary>
    [Range(1, 720)] public int StaleHours { get; set; } = 24;
}

public sealed class WeeklyReportOptions : ScheduleOptions
{
    /// <summary>Lưu thêm file Excel trên máy và ghi đường dẫn trong tin.</summary>
    public bool SaveExcel { get; set; } = true;
}

/// <summary>Phát hiện thay đổi sau mỗi lần đồng bộ dự án (CRM không có webhook).</summary>
public sealed class CrmChangesOptions
{
    public bool Enabled { get; set; } = true;
    public bool NewAssignments { get; set; } = true;
    public bool NewOverdue { get; set; } = true;
    /// <summary>Việc của người khác trong dự án bạn làm leader trễ từ số ngày này thì báo (0 = tắt).</summary>
    [Range(0, 60)] public int TeamLateDays { get; set; } = 3;
    public bool HealthChanges { get; set; } = true;
    public bool NewApprovals { get; set; } = true;
}
