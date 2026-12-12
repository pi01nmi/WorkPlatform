namespace WorkPlatform.Application.Owner;

/// <summary>Người dùng duy nhất của bản MVP: tài khoản CRM của chủ máy.</summary>
public sealed class OwnerOptions
{
    public const string Section = "Owner";

    /// <summary>userName CRM của chủ máy (vd "tuananh"). Dùng để lọc "việc của tôi".</summary>
    public string? CrmUserName { get; set; }
}
