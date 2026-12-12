using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Meals;

namespace WorkPlatform.Mcp;

/// <summary>Tool MCP suất ăn: trả ảnh thực đơn để Claude Desktop đọc nội dung (CRM không lưu thực đơn dạng chữ).</summary>
[McpServerToolType]
public sealed class MealTools(MealQueries meals, LocalClock clock)
{
    [McpServerTool(Name = "get_meal_menu", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lấy thực đơn suất ăn công ty của một ngày từ CRM: trả về ẢNH thực đơn (hãy đọc các món trong ảnh) " +
                 "kèm việc người dùng đã đăng ký suất nào chưa và giờ chốt đăng ký. Chỉ đọc, không đăng ký hay hủy suất ăn.")]
    public async Task<CallToolResult> GetMealMenu(
        [Description("Ngày cần xem, dạng yyyy-MM-dd. Bỏ trống = hôm nay (giờ Việt Nam).")] string? date = null,
        CancellationToken ct = default)
    {
        var today = clock.Today;
        var day = today;
        if (!string.IsNullOrWhiteSpace(date) && !DateOnly.TryParseExact(date.Trim(), "yyyy-MM-dd", out day))
            return Error($"Ngày không hợp lệ: '{date}'. Dùng dạng yyyy-MM-dd.");

        var info = await meals.GetDayAsync(day, ct);
        var sb = new StringBuilder();
        sb.AppendLine($"Ngày: {day:yyyy-MM-dd} ({MealText.DayName(day)}), hôm nay là {today:yyyy-MM-dd}.");
        if (info.IsMealDay is { } isMeal) sb.AppendLine($"Ngày có suất ăn: {(isMeal ? "có" : "không")} (loại ngày: {info.DayType}).");
        if (info.MenuError is not null) sb.AppendLine($"Lỗi đọc thực đơn: {info.MenuError}");
        else sb.AppendLine(info.HasMenuImage ? "CRM có ảnh thực đơn (đính kèm bên dưới)." : "CRM chưa có ảnh thực đơn cho ngày này.");
        if (!string.IsNullOrWhiteSpace(info.MenuNote)) sb.AppendLine($"Ghi chú thực đơn: {info.MenuNote}");
        if (info.RegistrationError is not null) sb.AppendLine($"Lỗi đọc đăng ký: {info.RegistrationError}");
        else if (info.Registration is { } r)
            sb.AppendLine(r.IsRegistered
                ? $"Người dùng đã đăng ký: Thực đơn {r.MenuNumber} ({r.Quantity} suất, {r.GuestCount} suất khách){(r.Note is null ? "" : $", ghi chú: {r.Note}")}."
                : "Người dùng chưa đăng ký suất ăn ngày này.");
        if (info.CutoffTime is not null) sb.AppendLine($"Giờ chốt đăng ký: {info.CutoffTime}{(info.CutoffPassed == true ? " (đã qua)" : "")}.");
        sb.AppendLine("Lưu ý: số thực đơn khi đăng ký trên CRM (1, 2, 3…) chưa được xác nhận là trùng với số 'Set' trong ảnh.");

        var content = new List<ContentBlock> { new TextContentBlock { Text = sb.ToString().TrimEnd() } };
        if (info.HasMenuImage)
        {
            try
            {
                var image = await meals.GetImageAsync(day, ct);
                if (image is not null) content.Add(ImageContentBlock.FromBytes(image.Content, image.ContentType));
            }
            catch (CrmApiException ex)
            {
                content.Add(new TextContentBlock { Text = $"Không tải được ảnh thực đơn: {ex.Message}" });
            }
        }
        return new CallToolResult { Content = content };
    }

    private static CallToolResult Error(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
