namespace WorkPlatform.Application.Crm;

/// <summary>
/// Cổng đọc dữ liệu Q ONE CRM. Chỉ có thao tác GET; mọi lệnh ghi bị chặn ở tầng HTTP (ReadOnlyGuardHandler).
/// </summary>
public interface ICrmClient
{
    Task<IReadOnlyList<CrmUserDto>> GetUsersAsync(CancellationToken ct);
    Task<IReadOnlyList<CrmUserLookupDto>> GetUserLookupAsync(CancellationToken ct);
    Task<IReadOnlyList<CrmDepartmentDto>> GetDepartmentsAsync(CancellationToken ct);
    Task<PagedResult<CrmProjectSummaryDto>> GetProjectsPageAsync(int page, int pageSize, CancellationToken ct);
    Task<CrmProjectDetailDto> GetProjectAsync(Guid projectId, CancellationToken ct);

    /// <summary>Hộp phê duyệt "của tôi" – "tôi" là danh tính của credential đang dùng (UNKNOWN với API key của NMI).</summary>
    Task<CrmApprovalInboxDto> GetApprovalInboxAsync(int page, int pageSize, CancellationToken ct);

    /// <summary>Danh mục dự án kèm đèn sức khỏe do CRM tính sẵn.</summary>
    Task<CrmPortfolioDto> GetPortfolioAsync(CancellationToken ct);

    /// <summary>Danh sách ngày có thực đơn trong khoảng [from, to].</summary>
    Task<IReadOnlyList<CrmMealMenuDto>> GetMealMenusAsync(DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>Ảnh thực đơn của một ngày; null khi ngày đó chưa có ảnh (404).</summary>
    Task<CrmMealImage?> GetMealMenuImageAsync(DateOnly date, CancellationToken ct);

    /// <summary>Lịch suất ăn và đăng ký "của tôi" trong một tháng.</summary>
    Task<CrmMyMealsDto> GetMyMealsAsync(int year, int month, CancellationToken ct);
}

public static class CrmClientExtensions
{
    /// <summary>Đọc hết các trang dự án. Dừng ở <paramref name="maxPages"/> để tránh vòng lặp vô hạn nếu API trả sai.</summary>
    public static async Task<IReadOnlyList<CrmProjectSummaryDto>> GetAllProjectsAsync(
        this ICrmClient client, int pageSize, CancellationToken ct, int maxPages = 200)
    {
        var all = new List<CrmProjectSummaryDto>();
        for (var page = 1; page <= maxPages; page++)
        {
            var result = await client.GetProjectsPageAsync(page, pageSize, ct);
            all.AddRange(result.Items);
            if (result.Items.Count == 0 || page >= result.TotalPages) break;
        }
        return all;
    }
}

/// <summary>Lỗi trả về từ CRM (HTTP không thành công hoặc dữ liệu không đọc được).</summary>
public sealed class CrmApiException(string endpoint, int? statusCode, string errorCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Endpoint { get; } = endpoint;
    public int? StatusCode { get; } = statusCode;
    public string ErrorCode { get; } = errorCode;
}
