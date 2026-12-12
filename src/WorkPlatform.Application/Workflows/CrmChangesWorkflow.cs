using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Application.Approvals;
using WorkPlatform.Application.Common;
using WorkPlatform.Application.Crm;
using WorkPlatform.Application.Notifications;
using WorkPlatform.Application.Reports;
using WorkPlatform.Domain.Crm;
using WorkPlatform.Domain.Workflows;

namespace WorkPlatform.Application.Workflows;

/// <summary>
/// W2 + Change Detector: sau mỗi lần đồng bộ dự án, so trạng thái hiện tại với snapshot lần trước để phát hiện
/// việc mới giao, việc mới quá hạn, việc của đội trễ ≥ N ngày (dự án bạn làm leader), đèn sức khỏe dự án đổi và yêu cầu duyệt mới.
/// Gom thành MỘT tin cho mỗi lần đồng bộ. Lần đầu mỗi loại chỉ ghi baseline, không báo (tránh gửi hàng loạt).
/// </summary>
public sealed class CrmChangesWorkflow(
    IPlatformDbContext db, ICrmClient crm, ApprovalQueries approvals, INotificationService notifications, LocalClock clock,
    IOptions<WorkflowOptions> options, ILogger<CrmChangesWorkflow> logger) : IWorkflow
{
    public const string BaselineMarker = "__baseline__";

    public string Key => "crm-changes";
    public string Name => "Thay đổi từ CRM (việc mới, quá hạn, sức khỏe dự án, yêu cầu mới)";
    public WorkflowTriggerKind TriggerKind => WorkflowTriggerKind.AfterSync;
    public ScheduleOptions? Schedule => null;
    public bool Enabled => options.Value.CrmChanges.Enabled;
    public bool RequiresFreshCache => false;

    private sealed record Item(string Key, string Value, string Line);
    private readonly List<string> _baselineKinds = [];

    public async Task<WorkflowResult> ExecuteAsync(WorkflowContext ctx, CancellationToken ct)
    {
        var o = options.Value.CrmChanges;
        var me = ctx.Owner.CrmUserId;
        var today = ctx.Today;
        var now = clock.UtcNow;

        var projects = (await db.CrmProjects.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct))
            .Where(p => p.IsRunning).ToDictionary(p => p.CrmId);
        var ids = projects.Keys.ToList();
        var nodes = (await db.CrmWbsNodes.AsNoTracking()
                .Where(n => !n.IsDeleted && n.Type == "Task" && ids.Contains(n.ProjectId)).ToListAsync(ct))
            .Where(n => n.IsOpen).ToList();
        var mine = nodes.Where(n => n.IsAssignedTo(me)).ToList();

        var sections = new List<(string Title, List<Item> Items)>();
        var notes = new List<string>();

        if (o.NewAssignments)
            sections.Add(("🆕 Việc mới giao cho bạn", await DiffAsync("assigned",
                mine.Select(n => new Item(n.CrmId.ToString("N"), "", Line(n, projects, today))), false, ct)));

        if (o.NewOverdue)
            sections.Add(("⏰ Việc vừa quá hạn", await DiffAsync("overdue",
                mine.Where(n => n.IsOverdue(today)).Select(n => new Item(n.CrmId.ToString("N"), $"{n.PlannedEnd:yyyy-MM-dd}", Line(n, projects, today))),
                true, ct)));

        if (o.TeamLateDays > 0)
        {
            var led = projects.Values.Where(p => p.LeaderId == me).Select(p => p.CrmId).ToHashSet();
            var teamLate = nodes.Where(n => led.Contains(n.ProjectId) && !n.IsAssignedTo(me)
                                            && n.PlannedEnd is { } e && today.DayNumber - e.DayNumber >= o.TeamLateDays);
            var names = await db.CrmUsers.AsNoTracking().ToDictionaryAsync(u => u.CrmId, u => u.FullName, ct);
            sections.Add(($"👥 Việc trong dự án bạn làm leader trễ từ {o.TeamLateDays} ngày", await DiffAsync("team-late",
                teamLate.Select(n => new Item(n.CrmId.ToString("N"), $"{n.PlannedEnd:yyyy-MM-dd}",
                    $"{Line(n, projects, today)} – {(n.PicId is { } pic && names.TryGetValue(pic, out var nm) ? nm : "chưa có PIC")}")),
                true, ct)));
        }

        if (o.HealthChanges)
        {
            try
            {
                var memberOf = await db.CrmProjectMembers.AsNoTracking().Where(m => m.UserId == me).Select(m => m.ProjectId).ToListAsync(ct);
                var myProjects = projects.Values.Where(p => p.LeaderId == me || memberOf.Contains(p.CrmId) || mine.Any(n => n.ProjectId == p.CrmId))
                    .Select(p => p.CrmId).ToHashSet();
                var portfolio = await crm.GetPortfolioAsync(ct);
                var previous = await db.ChangeSnapshots.AsNoTracking().Where(s => s.Kind == "health").ToDictionaryAsync(s => s.ItemKey, s => s.Value, ct);
                var items = portfolio.Items.Where(i => (i.Mine || myProjects.Contains(i.ProjectId)) && i.Health?.Overall is not null)
                    .Select(i =>
                    {
                        var key = i.ProjectId.ToString("N");
                        var old = previous.GetValueOrDefault(key);
                        var code = i.Code ?? (projects.TryGetValue(i.ProjectId, out var p) ? p.Code : "?");
                        return new Item(key, i.Health!.Overall!,
                            $"• {code} {i.Name}: {ReportText.HealthIcon(old)} {old} → {ReportText.HealthIcon(i.Health.Overall)} {i.Health.Overall}");
                    });
                // Dự án mới xuất hiện trong portfolio chỉ ghi nhận, không báo; chỉ báo khi đèn ĐỔI.
                sections.Add(("🚦 Đèn sức khỏe dự án thay đổi", await DiffAsync("health", items, true, ct, notifyNew: false)));
            }
            catch (CrmApiException ex)
            {
                notes.Add($"portfolio lỗi ({ex.ErrorCode})");
                logger.LogWarning("Bỏ qua phát hiện đổi sức khỏe dự án: {Message}", ex.Message);
            }
        }

        if (o.NewApprovals)
        {
            var r = await approvals.GetPendingAsync(ct);
            if (r.Error is null)
                sections.Add(("📝 Yêu cầu mới chờ bạn xử lý", await DiffAsync("approval",
                    r.Items.Select(a => new Item($"{a.TargetType}|{a.TargetRef ?? a.Title}", "",
                        $"• {a.TargetRef ?? a.TargetType} {a.Title}{(a.RequestedBy is null ? "" : $" – {a.RequestedBy}")}")), false, ct)));
            else
                notes.Add("hộp phê duyệt lỗi"); // không đụng snapshot khi đọc lỗi, tránh báo lại toàn bộ lần sau
        }

        var changed = sections.Where(s => s.Items.Count > 0).ToList();
        var counts = string.Join(", ", sections.Select(s => $"{s.Items.Count} {s.Title.Split(' ', 2)[1].ToLowerInvariant()}"));
        if (_baselineKinds.Count > 0) notes.Add($"lần đầu, đã ghi nhận trạng thái ban đầu cho: {string.Join(", ", _baselineKinds)}");
        var noteText = notes.Count > 0 ? $" ({string.Join("; ", notes)})" : "";

        if (changed.Count == 0 || !ctx.CanNotify)
        {
            await db.SaveChangesAsync(ct); // lưu snapshot
            return changed.Count == 0
                ? WorkflowResult.Skipped($"Không có thay đổi cần báo{noteText}.")
                : WorkflowResult.Skipped($"Chưa liên kết Zalo, chỉ cập nhật snapshot: {counts}{noteText}.");
        }

        var sb = new StringBuilder("🔔 Cập nhật từ CRM\n");
        foreach (var (title, items) in changed)
        {
            sb.AppendLine().AppendLine($"{title}: {items.Count}");
            foreach (var i in items.Take(WorkflowText.MaxLines)) sb.AppendLine(i.Line);
            if (items.Count > WorkflowText.MaxLines) sb.AppendLine($"…và {items.Count - WorkflowText.MaxLines} mục khác.");
        }
        sb.Append($"(Dữ liệu CRM lúc {clock.ToLocal(now):HH:mm dd/MM})");

        // EnqueueAsync lưu cả snapshot trong cùng SaveChanges: hoặc cả hai, hoặc không.
        await notifications.EnqueueAsync(new NotificationRequest(ctx.IdempotencyKey(), ctx.Category, sb.ToString()), ct);
        return WorkflowResult.Sent($"{counts}{noteText}.");
    }

    /// <summary>
    /// So danh sách hiện tại với snapshot của <paramref name="kind"/>: trả mục mới (và mục đổi giá trị nếu
    /// <paramref name="notifyOnChange"/>), cập nhật snapshot, xóa mục không còn. Lần đầu (chưa có marker) chỉ ghi baseline.
    /// Chưa SaveChanges: người gọi lưu.
    /// </summary>
    private async Task<List<Item>> DiffAsync(string kind, IEnumerable<Item> current, bool notifyOnChange, CancellationToken ct, bool notifyNew = true)
    {
        var now = clock.UtcNow;
        var existing = await db.ChangeSnapshots.Where(s => s.Kind == kind).ToDictionaryAsync(s => s.ItemKey, ct);
        var baseline = !existing.ContainsKey(BaselineMarker);
        if (baseline) _baselineKinds.Add(kind);
        if (baseline)
            db.ChangeSnapshots.Add(new ChangeSnapshot { Kind = kind, ItemKey = BaselineMarker, FirstSeenAtUtc = now, UpdatedAtUtc = now });

        var events = new List<Item>();
        var seen = new HashSet<string>();
        foreach (var item in current)
        {
            if (!seen.Add(item.Key)) continue;
            if (!existing.TryGetValue(item.Key, out var snap))
            {
                db.ChangeSnapshots.Add(new ChangeSnapshot { Kind = kind, ItemKey = item.Key, Value = item.Value, FirstSeenAtUtc = now, UpdatedAtUtc = now });
                if (!baseline && notifyNew) events.Add(item);
            }
            else if (snap.Value != item.Value)
            {
                snap.Value = item.Value;
                snap.UpdatedAtUtc = now;
                if (!baseline && notifyOnChange) events.Add(item);
            }
        }
        foreach (var gone in existing.Values.Where(s => s.ItemKey != BaselineMarker && !seen.Contains(s.ItemKey)))
            db.ChangeSnapshots.Remove(gone);
        return events;
    }

    private static string Line(CrmWbsNode n, IReadOnlyDictionary<Guid, CrmProject> projects, DateOnly today)
    {
        var code = projects.TryGetValue(n.ProjectId, out var p) ? p.Code : "?";
        var due = n.PlannedEnd?.ToString("dd/MM", WorkflowText.Vi) ?? "?";
        var late = n.PlannedEnd is { } e && e < today ? $" – trễ {today.DayNumber - e.DayNumber} ngày" : "";
        return $"• [{code}] {n.Code} {n.Name} – hạn {due}{late}";
    }
}
