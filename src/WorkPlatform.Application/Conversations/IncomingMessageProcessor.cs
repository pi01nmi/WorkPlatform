using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Zalo;
using WorkPlatform.Domain.Messaging;
using WorkPlatform.Domain.Notifications;

namespace WorkPlatform.Application.Conversations;

/// <summary>
/// Xử lý một tin đến: chống trùng → chỉ chấp nhận chat đã liên kết (hoặc lệnh /lienket) → chạy lệnh → đưa trả lời vào outbox.
/// </summary>
public sealed class IncomingMessageProcessor(
    IPlatformDbContext db,
    LinkingService linking,
    CommandHandler commands,
    INotificationService notifications,
    TimeProvider time,
    ILogger<IncomingMessageProcessor> logger)
{
    private const string Channel = NotificationService.ZaloBotChannel;

    public async Task<InboundStatus> ProcessAsync(ZaloIncomingMessage m, CancellationToken ct)
    {
        if (await db.InboundMessages.AnyAsync(x => x.Channel == Channel && x.EventKey == m.MessageId, ct))
        {
            logger.LogDebug("Bỏ qua tin trùng {MessageId}", m.MessageId);
            return InboundStatus.Ignored;
        }

        var inbound = new InboundMessage
        {
            Channel = Channel, EventKey = m.MessageId, EventName = m.EventName, ChatId = m.ChatId,
            SenderName = m.SenderName, Text = m.Text is { Length: > 2000 } t ? t[..2000] : m.Text,
            ReceivedAtUtc = time.GetUtcNow(),
        };
        db.InboundMessages.Add(inbound);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return InboundStatus.Ignored; // tin trùng đến đồng thời (unique index)
        }

        try
        {
            var reply = await BuildReplyAsync(m, inbound, ct);
            if (reply is not null)
            {
                await notifications.EnqueueAsync(new NotificationRequest(
                    $"reply:{m.MessageId}", "reply", reply, NotificationPriority.High, ChatId: m.ChatId), ct);
            }
            inbound.Status = inbound.Status == InboundStatus.Received ? InboundStatus.Processed : inbound.Status;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Lỗi xử lý tin {MessageId}", m.MessageId);
            inbound.Status = InboundStatus.Failed;
            inbound.Note = ex.GetType().Name;
        }
        inbound.ProcessedAtUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return inbound.Status;
    }

    private async Task<string?> BuildReplyAsync(ZaloIncomingMessage m, InboundMessage inbound, CancellationToken ct)
    {
        var text = (m.Text ?? "").Trim();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        var args = parts.Skip(1).ToArray();

        if (command == "/lienket")
        {
            if (args.Length == 0) return "Gõ: /lienket <mã 6 số hiển thị trên máy tính chạy WorkPlatform>";
            return await linking.TryLinkAsync(Channel, m.ChatId, m.SenderName, args[0], ct) switch
            {
                LinkResult.Linked => "✅ Đã liên kết Zalo này với WorkPlatform. Gõ /trogiup để xem lệnh.",
                LinkResult.TooManyAttempts => "Nhập sai quá nhiều lần. Hãy tạo mã mới trên máy tính.",
                _ => "Mã không đúng hoặc đã hết hạn.",
            };
        }

        var binding = await linking.GetActiveBindingAsync(Channel, ct);
        if (binding is null || binding.ChatId != m.ChatId)
        {
            // Không trả dữ liệu cho chat lạ; chỉ ghi nhận.
            inbound.Status = InboundStatus.Ignored;
            inbound.Note = "Chat chưa liên kết";
            logger.LogWarning("Bỏ qua tin từ chat chưa liên kết");
            return binding is null ? "Bot chưa được liên kết. Gõ /lienket <mã> với mã hiển thị trên máy tính chạy WorkPlatform." : null;
        }

        if (m.EventName != "message.text.received")
            return "Hiện tôi chỉ đọc được tin nhắn chữ. Gõ /trogiup để xem lệnh.";

        if (command == "/huylienket")
        {
            await linking.UnlinkAsync(Channel, m.ChatId, ct);
            return "Đã hủy liên kết. Bot sẽ không gửi thông báo cho chat này nữa.";
        }

        if (!command.StartsWith('/'))
            return "Tôi chỉ hiểu các lệnh bắt đầu bằng \"/\". Để hỏi tự do, hãy dùng Claude Desktop trên máy tính.\n\n" + CommandHandler.Help;

        return await commands.HandleAsync(command, args, ct);
    }
}
