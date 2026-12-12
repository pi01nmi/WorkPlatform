using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace WorkPlatform.FakeCrm;

/// <summary>
/// Giả lập đăng nhập CRM theo hình dạng OBSERVED: POST /auth/login, POST /auth/refresh, access token dạng JWT (có exp).
/// Token giả, không ký; chỉ dùng cho phát triển/kiểm thử.
/// </summary>
public sealed class FakeAuthState
{
    public string UserName { get; set; } = "dev1";
    public string Password { get; set; } = "dev-password"; // mật khẩu GIẢ
    public int AccessTokenSeconds { get; set; } = 600;
    public int LoginCount;
    public int RefreshCount;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _access = new();
    private readonly ConcurrentDictionary<string, bool> _refresh = new();

    public object Issue()
    {
        var exp = DateTimeOffset.UtcNow.AddSeconds(AccessTokenSeconds);
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { sub = UserName, exp = exp.ToUnixTimeSeconds() })))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var access = $"eyJhbGciOiJub25lIn0.{payload}.{Guid.NewGuid():N}";
        var refresh = Guid.NewGuid().ToString("N");
        _access[access] = exp;
        _refresh[refresh] = true;
        return new
        {
            accessToken = access, refreshToken = refresh, mustChangePassword = false,
            profile = new { userName = UserName, fullName = "Người dùng thử" },
        };
    }

    public bool IsValidAccess(string token) => _access.TryGetValue(token, out var exp) && exp > DateTimeOffset.UtcNow;
    public bool UseRefresh(string token) => _refresh.TryRemove(token, out _); // xoay vòng: dùng 1 lần
    public void RevokeAllAccessTokens() => _access.Clear();
}
