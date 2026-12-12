using System.Net;
using System.Net.Http.Headers;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace WorkPlatform.Infrastructure.Crm;

/// <summary>Chặn mọi request không phải GET/HEAD: nền tảng chỉ ĐỌC CRM (quy tắc dự án, giai đoạn MVP).</summary>
public sealed class ReadOnlyGuardHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            throw new InvalidOperationException($"CRM connector chỉ được phép đọc. Đã chặn {request.Method} {request.RequestUri?.AbsolutePath}.");
        return base.SendAsync(request, ct);
    }
}

/// <summary>
/// Gắn credential của nền tảng. Giá trị secret không bao giờ được ghi log.
/// Chế độ Login: lấy access token từ <see cref="CrmTokenProvider"/>; nếu CRM trả 401 thì bỏ token và thử lại đúng 1 lần.
/// </summary>
public sealed class CrmAuthHandler(IOptionsMonitor<CrmOptions> options, CrmTokenProvider? tokens = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var o = options.CurrentValue;
        switch (o.AuthMode)
        {
            case CrmAuthMode.None:
                return await base.SendAsync(request, ct);

            case CrmAuthMode.Login:
            {
                if (tokens is null) throw new InvalidOperationException("Chưa đăng ký CrmTokenProvider.");
                var token = await tokens.GetAccessTokenAsync(ct);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.TryAddWithoutValidation("X-QOne-Activity", "background");
                var response = await base.SendAsync(request, ct);
                if (response.StatusCode != HttpStatusCode.Unauthorized || request.Content is not null) return response;

                // Token bị thu hồi/hết hạn sớm: lấy token mới và thử lại một lần (chỉ với GET không có body).
                tokens.Invalidate(token);
                response.Dispose();
                token = await tokens.GetAccessTokenAsync(ct);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return await base.SendAsync(request, ct);
            }

            default:
                if (string.IsNullOrWhiteSpace(o.ApiKey))
                    throw new InvalidOperationException(
                        "Chưa cấu hình Crm:ApiKey. Đặt bằng 'dotnet user-secrets set Crm:ApiKey ...' hoặc biến môi trường WorkPlatform__Crm__ApiKey.");
                if (o.AuthMode == CrmAuthMode.Bearer)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);
                else
                    request.Headers.TryAddWithoutValidation(o.ApiKeyHeaderName, o.ApiKey);
                return await base.SendAsync(request, ct);
        }
    }
}

/// <summary>
/// Bộ đếm token bucket dùng chung cho mọi request tới CRM (singleton).
/// Tách khỏi handler vì IHttpClientFactory tạo lại chuỗi handler mỗi khi hết HandlerLifetime (mặc định 2 phút):
/// handler phải là transient, còn trạng thái giới hạn tốc độ phải sống suốt tiến trình.
/// </summary>
public sealed class CrmRateLimiter(IOptions<CrmOptions> options) : IDisposable
{
    private readonly TokenBucketRateLimiter _limiter = new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = options.Value.MaxRequestsPerSecond,
        TokensPerPeriod = options.Value.MaxRequestsPerSecond,
        ReplenishmentPeriod = TimeSpan.FromSeconds(1),
        QueueLimit = 1000,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        AutoReplenishment = true,
    });

    public ValueTask<RateLimitLease> AcquireAsync(CancellationToken ct) => _limiter.AcquireAsync(1, ct);

    public void Dispose() => _limiter.Dispose();
}

/// <summary>Giới hạn số request/giây tới CRM (token bucket dùng chung qua <see cref="CrmRateLimiter"/>).</summary>
public sealed class CrmRateLimitHandler(CrmRateLimiter limiter) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var lease = await limiter.AcquireAsync(ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Hàng đợi giới hạn tốc độ CRM đã đầy.");
        return await base.SendAsync(request, ct);
    }
}
