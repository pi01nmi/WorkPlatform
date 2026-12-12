using System.Globalization;
using System.Text;

namespace WorkPlatform.Application.Meals;

/// <summary>Định dạng tin nhắn suất ăn cho Zalo (văn bản thuần).</summary>
public static class MealText
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static string DayName(DateOnly d) => d.DayOfWeek switch
    {
        DayOfWeek.Monday => "T2",
        DayOfWeek.Tuesday => "T3",
        DayOfWeek.Wednesday => "T4",
        DayOfWeek.Thursday => "T5",
        DayOfWeek.Friday => "T6",
        DayOfWeek.Saturday => "T7",
        _ => "CN",
    };

    public static string Format(MealDayInfo info, DateOnly today, string? savedImagePath, string pageUrl, Func<DateTimeOffset, DateTime> toLocal)
    {
        var d = info.Date;
        var sb = new StringBuilder();
        var label = d == today ? "hôm nay" : d == today.AddDays(1) ? "ngày mai" : "";
        sb.AppendLine($"🍱 Suất ăn {DayName(d)} {d.ToString("dd/MM/yyyy", Vi)}{(label.Length > 0 ? $" ({label})" : "")}");

        if (info.IsMealDay == false)
            sb.AppendLine(info.DayType is "HOLIDAY" or "WEEKEND" ? "Ngày nghỉ, không có suất ăn." : "Ngày này không có suất ăn.");

        if (info.MenuError is not null) sb.AppendLine($"Thực đơn: không đọc được từ CRM ({info.MenuError})");
        else if (info.HasMenuImage)
        {
            var upd = info.MenuUpdatedAtUtc is { } u ? $" (cập nhật {toLocal(u):HH:mm dd/MM})" : "";
            sb.AppendLine($"Thực đơn: đã có ảnh{upd}.");
        }
        else if (info.IsMealDay != false) sb.AppendLine("Thực đơn: CRM chưa có ảnh thực đơn.");
        if (!string.IsNullOrWhiteSpace(info.MenuNote)) sb.AppendLine($"Ghi chú thực đơn: {info.MenuNote}");

        if (info.RegistrationError is not null) sb.AppendLine($"Đăng ký của bạn: không đọc được ({info.RegistrationError})");
        else if (info.Registration is { IsRegistered: true } r)
        {
            var menu = r.MenuNumber is { } n ? $"Thực đơn {n}" : "đã đăng ký";
            var guests = r.GuestCount > 0 ? $", {r.GuestCount} suất khách" : "";
            sb.AppendLine($"✅ Bạn đã đăng ký: {menu} ({r.Quantity} suất{guests}){(string.IsNullOrWhiteSpace(r.Note) ? "" : $" – ghi chú: {r.Note}")}");
        }
        else if (info.IsMealDay != false && info.Registration is not null)
        {
            sb.AppendLine(info.CutoffPassed == true
                ? "Bạn chưa đăng ký và đã quá giờ chốt."
                : $"⚠️ Bạn chưa đăng ký.{(info.CutoffTime is null ? "" : $" Hạn: trước {info.CutoffTime} ngày {d.ToString("dd/MM", Vi)}.")}");
        }

        if (savedImagePath is not null) sb.AppendLine($"💾 Ảnh đã lưu trên máy: {savedImagePath}");
        if (info.HasMenuImage || info.IsMealDay != false) sb.AppendLine($"Xem ảnh/đăng ký trên CRM: {pageUrl}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Đọc tham số ngày của /thucdon: trống = hôm nay, "mai", "dd/MM" hoặc "dd/MM/yyyy".</summary>
    public static bool TryParseDay(string[] args, DateOnly today, out DateOnly date)
    {
        date = today;
        if (args.Length == 0) return true;
        var a = args[0].Trim().ToLowerInvariant();
        if (a is "homnay" or "hôm" or "nay") return true;
        if (a is "mai" or "ngaymai") { date = today.AddDays(1); return true; }
        if (DateOnly.TryParseExact(a, ["d/M/yyyy", "dd/MM/yyyy"], Vi, DateTimeStyles.None, out date)) return true;
        if (DateOnly.TryParseExact($"{a}/{today.Year}", ["d/M/yyyy", "dd/MM/yyyy"], Vi, DateTimeStyles.None, out date)) return true;
        date = today;
        return false;
    }
}
