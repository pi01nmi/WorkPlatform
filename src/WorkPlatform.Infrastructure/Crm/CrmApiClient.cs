using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WorkPlatform.Application.Crm;

namespace WorkPlatform.Infrastructure.Crm;

/// <summary>
/// Client typed cho các endpoint OBSERVED của Q ONE CRM. Đây là API không chính thức (chưa có tài liệu NMI),
/// nên mọi ánh xạ được gom ở đây (anti-corruption layer) để dễ sửa khi CRM thay đổi.
/// </summary>
public sealed class CrmApiClient(HttpClient http, ILogger<CrmApiClient> logger) : ICrmClient
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new FlexibleDateOnlyConverter() },
    };

    public Task<IReadOnlyList<CrmUserDto>> GetUsersAsync(CancellationToken ct) =>
        GetAsync<IReadOnlyList<CrmUserDto>>("users", ct);

    public Task<IReadOnlyList<CrmUserLookupDto>> GetUserLookupAsync(CancellationToken ct) =>
        GetAsync<IReadOnlyList<CrmUserLookupDto>>("users/lookup", ct);

    public Task<IReadOnlyList<CrmDepartmentDto>> GetDepartmentsAsync(CancellationToken ct) =>
        GetAsync<IReadOnlyList<CrmDepartmentDto>>("departments/lookup", ct);

    public Task<PagedResult<CrmProjectSummaryDto>> GetProjectsPageAsync(int page, int pageSize, CancellationToken ct) =>
        GetAsync<PagedResult<CrmProjectSummaryDto>>($"projects?page={page}&pageSize={pageSize}", ct);

    public Task<CrmProjectDetailDto> GetProjectAsync(Guid projectId, CancellationToken ct) =>
        GetAsync<CrmProjectDetailDto>($"projects/{projectId}", ct);

    public Task<CrmApprovalInboxDto> GetApprovalInboxAsync(int page, int pageSize, CancellationToken ct) =>
        GetAsync<CrmApprovalInboxDto>($"approval-tasks/mine/inbox/groups?page={page}&pageSize={pageSize}&actionableOnly=true", ct);

    public Task<CrmPortfolioDto> GetPortfolioAsync(CancellationToken ct) =>
        GetAsync<CrmPortfolioDto>("project-reviews/portfolio", ct);

    public Task<IReadOnlyList<CrmMealMenuDto>> GetMealMenusAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        GetAsync<IReadOnlyList<CrmMealMenuDto>>($"timesheets/administration/meals/menus?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", ct);

    public Task<CrmMyMealsDto> GetMyMealsAsync(int year, int month, CancellationToken ct) =>
        GetAsync<CrmMyMealsDto>($"timesheets/administration/meals/mine?year={year}&month={month}", ct);

    /// <summary>Giới hạn kích thước ảnh tải về để tránh đọc nhầm một response khổng lồ vào bộ nhớ.</summary>
    internal const int MaxImageBytes = 10 * 1024 * 1024;

    public async Task<CrmMealImage?> GetMealMenuImageAsync(DateOnly date, CancellationToken ct)
    {
        var relativeUrl = $"timesheets/administration/meals/menus/{date:yyyy-MM-dd}/image";
        var endpoint = "/timesheets/administration/meals/menus/{date}/image";
        using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        request.Headers.Accept.Clear();
        request.Headers.Accept.ParseAdd("image/*");
        using var response = await SendAsync(request, endpoint, ct, allowNotFound: true);
        if (response is null) return null;

        var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new CrmApiException(endpoint, (int)response.StatusCode, "UnexpectedFormat",
                $"CRM trả '{contentType}' thay vì ảnh (có thể API đã thay đổi).");
        if (response.Content.Headers.ContentLength > MaxImageBytes)
            throw new CrmApiException(endpoint, (int)response.StatusCode, "TooLarge", "Ảnh thực đơn lớn bất thường (> 10 MB).");

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length == 0) throw new CrmApiException(endpoint, (int)response.StatusCode, "EmptyBody", "CRM trả ảnh rỗng.");
        if (bytes.Length > MaxImageBytes)
            throw new CrmApiException(endpoint, (int)response.StatusCode, "TooLarge", "Ảnh thực đơn lớn bất thường (> 10 MB).");
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        return new CrmMealImage(bytes, contentType, fileName);
    }

    private async Task<T> GetAsync<T>(string relativeUrl, CancellationToken ct)
    {
        var endpoint = "/" + relativeUrl.Split('?', 2)[0];
        using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        using var response = (await SendAsync(request, endpoint, ct, allowNotFound: false))!;
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(Json, ct);
            return value ?? throw new CrmApiException(endpoint, (int)response.StatusCode, "EmptyBody", "CRM trả nội dung rỗng.");
        }
        catch (JsonException ex)
        {
            throw new CrmApiException(endpoint, (int)response.StatusCode, "UnexpectedFormat",
                $"Định dạng response CRM không như dự kiến (có thể API đã thay đổi): {ex.Message}", ex);
        }
    }

    /// <summary>Gửi request, đổi lỗi mạng/HTTP thành <see cref="CrmApiException"/>. Trả null khi 404 và <paramref name="allowNotFound"/>.</summary>
    private async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, string endpoint, CancellationToken ct, bool allowNotFound)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new CrmApiException(endpoint, null, "NetworkError", $"Không kết nối được CRM: {ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            throw new CrmApiException(endpoint, null, "Timeout", "CRM không phản hồi kịp thời gian chờ.", ex);
        }
        catch (Polly.Timeout.TimeoutRejectedException ex)
        {
            throw new CrmApiException(endpoint, null, "Timeout", "CRM không phản hồi kịp thời gian chờ.", ex);
        }
        catch (Polly.CircuitBreaker.BrokenCircuitException ex)
        {
            throw new CrmApiException(endpoint, null, "CircuitOpen", "Tạm ngừng gọi CRM do lỗi liên tiếp (circuit breaker).", ex);
        }

        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return null;
            var (code, detail) = await ReadProblemAsync(response, ct);
            logger.LogWarning("CRM trả {StatusCode} cho {Endpoint} ({ErrorCode})", (int)response.StatusCode, endpoint, code);
            throw new CrmApiException(endpoint, (int)response.StatusCode, code, Describe(response.StatusCode, detail));
        }
    }

    private static async Task<(string Code, string? Detail)> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var fallback = $"Http{(int)response.StatusCode}";
        try
        {
            if (response.Content.Headers.ContentType?.MediaType is "application/problem+json" or "application/json")
            {
                var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(Json, ct);
                var code = problem?.Code ?? problem?.Error ?? problem?.Title ?? fallback;
                return (code, problem?.Detail);
            }
        }
        catch (JsonException) { /* bỏ qua, dùng mã mặc định */ }
        return (fallback, null);
    }

    private static string Describe(HttpStatusCode status, string? detail) => status switch
    {
        HttpStatusCode.Unauthorized => "CRM từ chối xác thực (401). Kiểm tra API key/header hoặc key đã hết hạn.",
        HttpStatusCode.Forbidden => "Credential không có quyền đọc dữ liệu này (403).",
        HttpStatusCode.NotFound => "Không tìm thấy endpoint/bản ghi (404) – có thể API CRM đã thay đổi.",
        (HttpStatusCode)429 => "CRM giới hạn tần suất (429).",
        _ => $"CRM trả lỗi {(int)status}{(detail is null ? "" : $": {detail}")}",
    };

    private sealed record ProblemDto(string? Title, string? Detail, string? Code, string? Error);
}

/// <summary>CRM trả ngày dạng "yyyy-MM-dd" hoặc ISO datetime; chuyển cả hai về DateOnly.</summary>
internal sealed class FlexibleDateOnlyConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var s = reader.GetString();
        if (string.IsNullOrEmpty(s)) throw new JsonException("Ngày rỗng");
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", out var d)) return d;
        if (DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
            return DateOnly.FromDateTime(dto.Date);
        throw new JsonException($"Không đọc được ngày: {s}");
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd"));
}
