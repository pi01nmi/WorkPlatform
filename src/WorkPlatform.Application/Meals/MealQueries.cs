using Microsoft.Extensions.Logging;
using WorkPlatform.Application.Crm;

namespace WorkPlatform.Application.Meals;

public sealed record MealRegistration(bool IsRegistered, int? MenuNumber, int Quantity, int GuestCount, string? Note);

/// <summary>Tình trạng suất ăn của một ngày. Mỗi phần có lỗi riêng để một API lỗi không làm hỏng cả câu trả lời.</summary>
public sealed record MealDayInfo(
    DateOnly Date,
    bool? IsMealDay,
    string? DayType,
    bool HasMenuImage,
    DateTimeOffset? MenuUpdatedAtUtc,
    string? MenuNote,
    MealRegistration? Registration,
    string? CutoffTime,
    bool? CutoffPassed,
    string? MenuError,
    string? RegistrationError);

/// <summary>
/// Đọc thực đơn và đăng ký suất ăn TRỰC TIẾP từ CRM (không cache). Chỉ đọc: không đăng ký/hủy suất.
/// Thực đơn chỉ có dạng ảnh; nội dung chữ do người (hoặc Claude Desktop qua MCP) đọc từ ảnh.
/// </summary>
public sealed class MealQueries(ICrmClient crm, ILogger<MealQueries> logger)
{
    public async Task<MealDayInfo> GetDayAsync(DateOnly date, CancellationToken ct)
    {
        CrmMealMenuDto? menu = null;
        string? menuError = null;
        try
        {
            var menus = await crm.GetMealMenusAsync(date, date, ct);
            menu = menus.FirstOrDefault(m => m.Date == date);
        }
        catch (CrmApiException ex)
        {
            logger.LogWarning("Không đọc được thực đơn {Date}: {Code}", date, ex.ErrorCode);
            menuError = ex.Message;
        }

        CrmMealDayDto? day = null;
        CrmMealCellDto? cell = null;
        string? cutoff = null, regError = null;
        try
        {
            var mine = await crm.GetMyMealsAsync(date.Year, date.Month, ct);
            day = mine.Days?.FirstOrDefault(d => d.Date == date);
            cell = mine.Cells?.FirstOrDefault(c => c.Date == date);
            cutoff = mine.CutoffTime;
        }
        catch (CrmApiException ex)
        {
            logger.LogWarning("Không đọc được đăng ký suất ăn {Date}: {Code}", date, ex.ErrorCode);
            regError = ex.Message;
        }

        return new MealDayInfo(
            date,
            day?.IsMealDay,
            day?.DayType,
            menu?.HasImage == true,
            menu?.UpdatedAtUtc is { } u ? new DateTimeOffset(DateTime.SpecifyKind(u, DateTimeKind.Utc)) : null,
            menu?.Note,
            cell is null ? (day is null ? null : new MealRegistration(false, null, 0, 0, null))
                : new MealRegistration(cell.IsRegistered, cell.IsRegistered ? cell.MenuNumber : null, cell.Quantity, cell.GuestCount, cell.Note),
            cutoff,
            day?.CutoffPassed,
            menuError,
            regError);
    }

    /// <summary>Tải ảnh thực đơn; null nếu ngày đó chưa có ảnh.</summary>
    public Task<CrmMealImage?> GetImageAsync(DateOnly date, CancellationToken ct) => crm.GetMealMenuImageAsync(date, ct);
}
