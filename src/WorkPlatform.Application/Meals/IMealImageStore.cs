using WorkPlatform.Application.Crm;

namespace WorkPlatform.Application.Meals;

/// <summary>Lưu ảnh thực đơn trên máy người dùng (để mở xem khi cần, không gửi ra ngoài).</summary>
public interface IMealImageStore
{
    /// <summary>Ghi ảnh của ngày <paramref name="date"/>, trả đường dẫn file. Ghi đè ảnh cũ cùng ngày.</summary>
    Task<string> SaveAsync(DateOnly date, CrmMealImage image, CancellationToken ct);
}
