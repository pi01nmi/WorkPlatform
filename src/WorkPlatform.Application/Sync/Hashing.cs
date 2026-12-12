using System.Security.Cryptography;
using System.Text;

namespace WorkPlatform.Application.Sync;

internal static class Hashing
{
    /// <summary>Hash ổn định của các trường nghiệp vụ, dùng để phát hiện thay đổi giữa hai lần sync.</summary>
    public static string Of(params object?[] fields)
    {
        var sb = new StringBuilder();
        foreach (var f in fields)
        {
            sb.Append(f switch
            {
                null => "␀",
                DateOnly d => d.ToString("yyyy-MM-dd"),
                decimal m => m.ToString(System.Globalization.CultureInfo.InvariantCulture),
                IEnumerable<string> list => string.Join(";", list),
                _ => Convert.ToString(f, System.Globalization.CultureInfo.InvariantCulture),
            });
            sb.Append('␟');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..32];
    }
}
