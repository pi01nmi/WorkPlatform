using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Domain.Audit;
using WorkPlatform.Domain.Messaging;

namespace WorkPlatform.Application.Conversations;

public enum LinkResult { Linked, InvalidOrExpired, TooManyAttempts }

/// <summary>
/// Liên kết chat Zalo với chủ máy. Mã 6 số được tạo và HIỂN THỊ TRÊN MÁY TÍNH (console/log của dịch vụ);
/// người dùng nhắn "/lienket &lt;mã&gt;" cho bot ⇒ chứng minh người nhắn có quyền truy cập máy.
/// </summary>
public sealed class LinkingService(IPlatformDbContext db, TimeProvider time)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public const int MaxFailedAttempts = 5;

    public async Task<string> CreateCodeAsync(string channel, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        // Vô hiệu các mã cũ chưa dùng.
        foreach (var old in await db.LinkCodes.Where(c => c.Channel == channel && c.ConsumedAtUtc == null).ToListAsync(ct))
            old.ExpiresAtUtc = now;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        db.LinkCodes.Add(new LinkCode { Channel = channel, CodeHash = Hash(code), CreatedAtUtc = now, ExpiresAtUtc = now + CodeLifetime });
        await db.SaveChangesAsync(ct);
        return code;
    }

    public async Task<LinkResult> TryLinkAsync(string channel, string chatId, string? displayName, string code, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var active = await db.LinkCodes
            .Where(c => c.Channel == channel && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .OrderByDescending(c => c.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (active is null) return LinkResult.InvalidOrExpired;
        if (active.FailedAttempts >= MaxFailedAttempts) return LinkResult.TooManyAttempts;

        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(active.CodeHash), Encoding.ASCII.GetBytes(Hash(code.Trim()))))
        {
            active.FailedAttempts++;
            if (active.FailedAttempts >= MaxFailedAttempts) active.ExpiresAtUtc = now;
            Audit("channel.link.failed", chatId, "Failed");
            await db.SaveChangesAsync(ct);
            return active.FailedAttempts >= MaxFailedAttempts ? LinkResult.TooManyAttempts : LinkResult.InvalidOrExpired;
        }

        active.ConsumedAtUtc = now;
        active.ConsumedByChatId = chatId;
        foreach (var b in await db.ChannelBindings.Where(b => b.Channel == channel && b.RevokedAtUtc == null).ToListAsync(ct))
            b.RevokedAtUtc = now; // bản một người dùng: chỉ một chat còn hiệu lực
        db.ChannelBindings.Add(new ChannelBinding { Channel = channel, ChatId = chatId, DisplayName = displayName, VerifiedAtUtc = now });
        Audit("channel.link.confirmed", chatId, "Succeeded");
        await db.SaveChangesAsync(ct);
        return LinkResult.Linked;
    }

    public async Task<bool> UnlinkAsync(string channel, string chatId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bindings = await db.ChannelBindings.Where(b => b.Channel == channel && b.ChatId == chatId && b.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var b in bindings) b.RevokedAtUtc = now;
        if (bindings.Count > 0) Audit("channel.link.revoked", chatId, "Succeeded");
        await db.SaveChangesAsync(ct);
        return bindings.Count > 0;
    }

    public Task<ChannelBinding?> GetActiveBindingAsync(string channel, CancellationToken ct) =>
        db.ChannelBindings.AsNoTracking().Where(b => b.Channel == channel && b.RevokedAtUtc == null)
            .OrderByDescending(b => b.VerifiedAtUtc).FirstOrDefaultAsync(ct);

    private void Audit(string action, string chatId, string outcome) => db.AuditLogs.Add(new AuditLog
    {
        OccurredAtUtc = time.GetUtcNow(), ActorType = "User", ActorId = $"zalo:{chatId}", Action = action,
        TargetType = "ChannelBinding", Outcome = outcome,
    });

    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("wp-link:" + code)));
}
