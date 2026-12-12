using System.ComponentModel.DataAnnotations;

namespace WorkPlatform.Infrastructure.Crm;

/// <summary>
/// Login: đăng nhập bằng tài khoản CRM qua POST auth/login rồi tự làm mới bằng auth/refresh (OBSERVED 12/12/2026 từ
/// frontend crm.nmi.vn: CRM KHÔNG có cơ chế API key). ApiKey/Bearer giữ lại cho trường hợp NMI cấp credential riêng.
/// </summary>
public enum CrmAuthMode { ApiKey, Bearer, None, Login }

/// <summary>
/// Cấu hình kết nối CRM. <see cref="ApiKey"/> là SECRET: chỉ đặt qua User Secrets, biến môi trường
/// (<c>WorkPlatform__Crm__ApiKey</c>) hoặc kho secret của Windows, KHÔNG đặt trong appsettings.json hay Git.
/// </summary>
public sealed class CrmOptions
{
    public const string Section = "Crm";

    [Required, Url] public string BaseUrl { get; set; } = "https://crm.nmi.vn/api/v1/";

    public CrmAuthMode AuthMode { get; set; } = CrmAuthMode.ApiKey;

    /// <summary>Tên header chứa API key. UNKNOWN: cần NMI xác nhận (05 §4). Mặc định giả định "X-Api-Key".</summary>
    [Required] public string ApiKeyHeaderName { get; set; } = "X-Api-Key";

    public string? ApiKey { get; set; }

    /// <summary>Tên đăng nhập CRM (chế độ Login). Không phải secret nhưng chỉ đặt qua User Secrets cùng mật khẩu.</summary>
    public string? UserName { get; set; }

    /// <summary>
    /// Mật khẩu CRM đã mã hóa bằng Windows DPAPI (CurrentUser), dạng hex do PowerShell ConvertFrom-SecureString tạo
    /// (setup-secrets.cmd). Chỉ tài khoản Windows đã mã hóa mới giải mã được. Ưu tiên hơn <see cref="Password"/>.
    /// </summary>
    public string? PasswordProtected { get; set; }

    /// <summary>Mật khẩu dạng thường: CHỈ dùng cho test/giả lập hoặc biến môi trường tạm. Không lưu vào file.</summary>
    public string? Password { get; set; }

    /// <summary>Sau khi đăng nhập thất bại (sai mật khẩu, bị giới hạn), chờ bấy nhiêu phút mới thử lại để tránh khóa tài khoản.</summary>
    [Range(1, 1440)] public int LoginFailureBackoffMinutes { get; set; } = 15;

    /// <summary>Làm mới access token sớm bấy nhiêu giây trước khi hết hạn.</summary>
    [Range(0, 3600)] public int TokenRefreshSkewSeconds { get; set; } = 60;

    [Range(1, 120)] public int AttemptTimeoutSeconds { get; set; } = 10;
    [Range(1, 300)] public int TotalTimeoutSeconds { get; set; } = 30;
    [Range(0, 10)] public int MaxRetryAttempts { get; set; } = 3;
    /// <summary>Độ trễ cơ sở giữa các lần thử lại (exponential + jitter).</summary>
    [Range(0, 60000)] public int RetryBaseDelayMilliseconds { get; set; } = 1000;
    /// <summary>Giới hạn tốc độ phía client để không gây tải cho CRM.</summary>
    [Range(1, 100)] public int MaxRequestsPerSecond { get; set; } = 5;
}
