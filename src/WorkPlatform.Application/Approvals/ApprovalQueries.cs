using Microsoft.Extensions.Logging;
using WorkPlatform.Application.Crm;

namespace WorkPlatform.Application.Approvals;

public sealed record PendingApproval(string TargetType, string? TargetRef, string Title, string? StepName,
    string? RequestedBy, DateTimeOffset? WaitingSinceUtc, int PendingTaskCount);

public sealed record PendingApprovalsResult(IReadOnlyList<PendingApproval> Items, int Total,
    IReadOnlyDictionary<string, int> CountsByType, DateTimeOffset FetchedAtUtc, string? Error);

/// <summary>
/// Yêu cầu đang chờ xử lý – đọc TRỰC TIẾP từ CRM (không cache) vì cần mới.
/// Lưu ý: endpoint "mine" trả theo danh tính của credential; nếu credential là tài khoản dịch vụ thì đây là hộp của tài khoản đó.
/// Chỉ đọc: nền tảng không duyệt/từ chối.
/// </summary>
public sealed class ApprovalQueries(ICrmClient crm, TimeProvider time, ILogger<ApprovalQueries> logger)
{
    public async Task<PendingApprovalsResult> GetPendingAsync(CancellationToken ct, int maxPages = 5)
    {
        var items = new List<PendingApproval>();
        var counts = new Dictionary<string, int>();
        var total = 0;
        try
        {
            for (var page = 1; page <= maxPages; page++)
            {
                var r = await crm.GetApprovalInboxAsync(page, 50, ct);
                total = r.Total;
                if (page == 1 && r.CountsByTargetType is not null)
                    foreach (var kv in r.CountsByTargetType) counts[kv.Key] = kv.Value;
                foreach (var g in r.Items)
                {
                    var first = g.Items?.FirstOrDefault();
                    items.Add(new PendingApproval(
                        g.TargetType ?? first?.Instance?.TargetType ?? "?",
                        g.TargetRef ?? first?.Instance?.TargetRef,
                        g.TargetTitle ?? first?.Instance?.TargetTitle ?? "(không tiêu đề)",
                        first?.Task?.StepName,
                        first?.Instance?.RequestedByName,
                        g.OldestWaitingAtUtc ?? first?.Task?.AssignedAtUtc,
                        g.PendingTaskCount));
                }
                if (r.Items.Count == 0 || page >= r.TotalPages) break;
            }
        }
        catch (CrmApiException ex)
        {
            logger.LogWarning("Không đọc được hộp phê duyệt: {Code}", ex.ErrorCode);
            return new PendingApprovalsResult([], 0, counts, time.GetUtcNow(), ex.Message);
        }
        var ordered = items.OrderBy(i => i.WaitingSinceUtc ?? DateTimeOffset.MaxValue).ToList();
        return new PendingApprovalsResult(ordered, Math.Max(total, ordered.Count), counts, time.GetUtcNow(), null);
    }
}
