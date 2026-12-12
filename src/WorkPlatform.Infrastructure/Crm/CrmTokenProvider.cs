using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Crm;

namespace WorkPlatform.Infrastructure.Crm;

/// <summary>
/// Phiên đăng nhập CRM cho chế độ <see cref="CrmAuthMode.Login"/> (OBSERVED 12/12/2026 từ frontend crm.nmi.vn):
/// POST auth/login {userNameOrEmail, password, rememberMe} → {accessToken, refreshToken, ...};
/// POST auth/refresh {refreshToken} → cặp token mới (refresh token xoay vòng).
/// Token chỉ giữ trong bộ nhớ, không ghi file/log. Sau khi đăng nhập thất bại sẽ tạm dừng
/// <see cref="CrmOptions.LoginFailureBackoffMinutes"/> phút để không làm khóa tài khoản.
/// </summary>
public sealed class CrmTokenProvider(
    IHttpClientFactory httpFactory,
    IOptionsMonitor<CrmOptions> options,
    TimeProvider time,
    ILogger<CrmTokenProvider> logger)
{
    public const string HttpClientName = "crm-auth";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset _expiresAt;
    private DateTimeOffset _blockedUntil;
    private string? _lastFailure;

    /// <summary>Tên hiển thị của tài khoản đã đăng nhập (từ profile trả về), để check báo cáo. Không phải secret.</summary>
    public string? SignedInAs { get; private set; }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (_accessToken is { } cached && IsFresh()) return cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (_accessToken is { } again && IsFresh()) return again;

            if (_refreshToken is not null)
            {
                try
                {
                    await RefreshAsync(ct);
                    return _accessToken!;
                }
                catch (CrmApiException ex) when (ex.StatusCode is 400 or 401 or 403)
                {
                    logger.LogInformation("CRM refresh token không còn hợp lệ ({Code}), đăng nhập lại", ex.ErrorCode);
                    _refreshToken = null;
                }
            }

            await LoginAsync(ct);
            return _accessToken!;
        }
        finally { _gate.Release(); }
    }

    private bool IsFresh() =>
        time.GetUtcNow().AddSeconds(options.CurrentValue.TokenRefreshSkewSeconds) < _expiresAt;

    /// <summary>Bỏ access token hiện tại (khi CRM trả 401) để lần sau làm mới/đăng nhập lại.</summary>
    public void Invalidate(string rejectedToken)
    {
        if (_accessToken == rejectedToken) _expiresAt = DateTimeOffset.MinValue;
    }

    private async Task LoginAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now < _blockedUntil)
            throw new CrmApiException("auth/login", null, "login_paused",
                $"Đăng nhập CRM tạm dừng tới {_blockedUntil.ToLocalTime():HH:mm} sau lần thất bại trước ({_lastFailure}). " +
                "Kiểm tra tài khoản/mật khẩu bằng setup-secrets.cmd rồi khởi động lại.");

        var o = options.CurrentValue;
        var userName = o.UserName?.Trim();
        if (string.IsNullOrEmpty(userName))
            throw new InvalidOperationException("Chưa cấu hình Crm:UserName cho chế độ đăng nhập. Chạy setup-secrets.cmd.");
        var password = ResolvePassword(o);

        try
        {
            var body = new { userNameOrEmail = userName, password, rememberMe = true };
            var tokens = await PostAsync("auth/login", body, ct);
            Accept(tokens);
            _lastFailure = null;
            logger.LogInformation("Đã đăng nhập CRM ({User}), access token hết hạn lúc {Expires:HH:mm}", SignedInAs ?? userName, _expiresAt.ToLocalTime());
            if (tokens.MustChangePassword)
                logger.LogWarning("CRM yêu cầu đổi mật khẩu cho tài khoản này. Đổi trên web CRM rồi chạy lại setup-secrets.cmd.");
        }
        catch (CrmApiException ex) when (ex.StatusCode is 400 or 401 or 403 or 423 or 429)
        {
            _blockedUntil = time.GetUtcNow().AddMinutes(o.LoginFailureBackoffMinutes);
            _lastFailure = ex.ErrorCode;
            logger.LogError("Đăng nhập CRM thất bại ({Code}, HTTP {Status}); tạm dừng {Minutes} phút", ex.ErrorCode, ex.StatusCode, o.LoginFailureBackoffMinutes);
            throw;
        }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        var tokens = await PostAsync("auth/refresh", new { refreshToken = _refreshToken }, ct);
        Accept(tokens);
        logger.LogDebug("Đã làm mới access token CRM");
    }

    private void Accept(TokenResponse t)
    {
        if (string.IsNullOrWhiteSpace(t.AccessToken))
            throw new CrmApiException("auth", null, "invalid_auth_response", "CRM không trả accessToken.");
        _accessToken = t.AccessToken;
        if (!string.IsNullOrWhiteSpace(t.RefreshToken)) _refreshToken = t.RefreshToken;
        _expiresAt = ReadJwtExpiry(t.AccessToken) ?? time.GetUtcNow().AddMinutes(5);
        var name = t.Profile?.FullName ?? t.Profile?.UserName;
        if (!string.IsNullOrWhiteSpace(name)) SignedInAs = name;
    }

    private async Task<TokenResponse> PostAsync(string path, object body, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync(path, body, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new CrmApiException(path, null, "network_error", $"Không gọi được {path}: {ex.Message}", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var code = await ReadErrorCodeAsync(response, ct);
                throw new CrmApiException(path, (int)response.StatusCode, code, $"CRM từ chối {path}: HTTP {(int)response.StatusCode} {code}");
            }
            return await response.Content.ReadFromJsonAsync<TokenResponse>(CrmApiClient.Json, ct)
                ?? throw new CrmApiException(path, (int)response.StatusCode, "invalid_auth_response", "Phản hồi đăng nhập rỗng.");
        }
    }

    /// <summary>Lấy mã lỗi ngắn (code/error/title) từ ProblemDetails; không trả nguyên body để tránh lộ dữ liệu.</summary>
    private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            foreach (var name in new[] { "code", "errorCode", "error", "title" })
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
                    v.GetString() is { Length: > 0 and <= 80 } s)
                    return s;
        }
        catch (JsonException) { }
        return $"http_{(int)response.StatusCode}";
    }

    internal static DateTimeOffset? ReadJwtExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            return doc.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var secs)
                ? DateTimeOffset.FromUnixTimeSeconds(secs)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    internal static string ResolvePassword(CrmOptions o)
    {
        if (!string.IsNullOrWhiteSpace(o.PasswordProtected))
        {
            if (!OperatingSystem.IsWindows())
                throw new InvalidOperationException("Crm:PasswordProtected chỉ giải mã được trên Windows (DPAPI).");
            return UnprotectWindows(o.PasswordProtected.Trim());
        }
        if (!string.IsNullOrEmpty(o.Password)) return o.Password;
        throw new InvalidOperationException("Chưa cấu hình mật khẩu CRM (Crm:PasswordProtected). Chạy setup-secrets.cmd.");
    }

    [SupportedOSPlatform("windows")]
    private static string UnprotectWindows(string hex)
    {
        try
        {
            var plain = ProtectedData.Unprotect(Convert.FromHexString(hex), null, DataProtectionScope.CurrentUser);
            return Encoding.Unicode.GetString(plain); // SecureString của PowerShell là UTF-16
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException(
                "Không giải mã được Crm:PasswordProtected. Mật khẩu phải được nhập bằng setup-secrets.cmd dưới đúng tài khoản Windows đang chạy dịch vụ.", ex);
        }
    }

    private sealed record TokenResponse(string? AccessToken, string? RefreshToken, bool MustChangePassword, TokenProfile? Profile);
    private sealed record TokenProfile(string? UserName, string? FullName);
}
