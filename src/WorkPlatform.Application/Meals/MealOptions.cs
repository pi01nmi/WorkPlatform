using System.ComponentModel.DataAnnotations;

namespace WorkPlatform.Application.Meals;

public sealed class MealOptions
{
    public const string Section = "Meals";

    /// <summary>Trang đăng ký suất ăn trên CRM, gửi kèm tin Zalo để mở xem ảnh (bot Zalo không gửi được ảnh cần đăng nhập).</summary>
    [Required] public string CrmPageUrl { get; set; } = "https://crm.nmi.vn/administration?view=meal-register";

    /// <summary>Thư mục lưu ảnh thực đơn trên máy. Để trống: %ProgramData%\WorkPlatform\meals.</summary>
    public string? ImageFolder { get; set; }

    /// <summary>Số ngày giữ ảnh cũ trong thư mục; 0 = không tự xóa.</summary>
    [Range(0, 3650)] public int KeepImagesDays { get; set; } = 60;

    /// <summary>Bật nhắc thực đơn mỗi sáng ngày có suất ăn qua Zalo.</summary>
    public bool MorningReminderEnabled { get; set; } = true;

    /// <summary>Giờ bắt đầu nhắc (giờ địa phương). Nếu lúc đó CRM chưa có ảnh, dịch vụ thử lại tới <see cref="ReminderUntil"/>.</summary>
    public TimeOnly ReminderFrom { get; set; } = new(8, 0);

    /// <summary>Sau giờ này không nhắc nữa (nên trùng giờ chốt đăng ký của CRM, hiện là 09:15).</summary>
    public TimeOnly ReminderUntil { get; set; } = new(9, 15);

    /// <summary>Chỉ nhắc khi bạn CHƯA đăng ký suất ăn hôm đó.</summary>
    public bool RemindOnlyWhenNotRegistered { get; set; }

    [Range(1, 60)] public int CheckIntervalMinutes { get; set; } = 5;
}
