using System.ComponentModel.DataAnnotations;

namespace WorkPlatform.Application.Sync;

public sealed class SyncOptions
{
    public const string Section = "Sync";

    public bool Enabled { get; set; } = true;

    [Range(5, 1440)] public int DirectoryIntervalMinutes { get; set; } = 60;
    [Range(1, 1440)] public int ProjectsIntervalMinutes { get; set; } = 15;
    [Range(10, 200)] public int ProjectPageSize { get; set; } = 50;

    /// <summary>Không đọc lại chi tiết dự án đã kết thúc nếu thông tin tóm tắt không đổi.</summary>
    public bool SkipUnchangedFinishedProjects { get; set; } = true;

    /// <summary>Nhóm danh sách trùng khóa hoặc khóa rỗng sẽ bị bỏ qua và ghi lỗi; vượt ngưỡng này thì cả lượt sync bị hủy.</summary>
    [Range(0, 1000)] public int MaxItemErrorsPerRun { get; set; } = 20;

    /// <summary>Múi giờ dùng để tính "hôm nay" khi xác định việc quá hạn.</summary>
    public string TimeZoneId { get; set; } = "Asia/Ho_Chi_Minh";
}
