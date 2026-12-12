using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;

namespace WorkPlatform.Application.Owner;

public sealed record OwnerInfo(Guid CrmUserId, string FullName, string UserName);

/// <summary>Xác định tài khoản CRM của chủ máy từ cấu hình Owner:CrmUserName (userName hoặc email).</summary>
public sealed class OwnerResolver(IPlatformDbContext db, IOptions<OwnerOptions> options)
{
    public async Task<OwnerInfo?> GetAsync(CancellationToken ct)
    {
        var name = options.Value.CrmUserName;
        if (string.IsNullOrWhiteSpace(name)) return null;
        var lower = name.Trim().ToLowerInvariant();
        return await db.CrmUsers.AsNoTracking()
            .Where(u => !u.IsDeleted && (u.UserName.ToLower() == lower || (u.Email != null && u.Email.ToLower() == lower)))
            .Select(u => new OwnerInfo(u.CrmId, u.FullName, u.UserName))
            .FirstOrDefaultAsync(ct);
    }
}
