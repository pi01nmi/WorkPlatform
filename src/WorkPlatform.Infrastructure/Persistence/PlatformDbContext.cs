using WorkPlatform.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using WorkPlatform.Application.Abstractions;
using WorkPlatform.Domain.Audit;
using WorkPlatform.Domain.Crm;
using WorkPlatform.Domain.Messaging;
using WorkPlatform.Domain.Notifications;
using WorkPlatform.Domain.Sync;

namespace WorkPlatform.Infrastructure.Persistence;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : DbContext(options), IPlatformDbContext
{
    public DbSet<CrmUser> CrmUsers => Set<CrmUser>();
    public DbSet<CrmDepartment> CrmDepartments => Set<CrmDepartment>();
    public DbSet<CrmProject> CrmProjects => Set<CrmProject>();
    public DbSet<CrmProjectMember> CrmProjectMembers => Set<CrmProjectMember>();
    public DbSet<CrmWbsNode> CrmWbsNodes => Set<CrmWbsNode>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<SyncError> SyncErrors => Set<SyncError>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<InboundMessage> InboundMessages => Set<InboundMessage>();
    public DbSet<ChannelBinding> ChannelBindings => Set<ChannelBinding>();
    public DbSet<LinkCode> LinkCodes => Set<LinkCode>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationAttempt> NotificationAttempts => Set<NotificationAttempt>();
    public DbSet<WorkflowExecution> WorkflowExecutions => Set<WorkflowExecution>();
    public DbSet<ChangeSnapshot> ChangeSnapshots => Set<ChangeSnapshot>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite không sắp xếp/so sánh được DateTimeOffset dạng TEXT: lưu dạng số (UTC ticks).
        builder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        builder.Properties<decimal>().HavePrecision(9, 2);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<CrmUser>(e =>
        {
            e.ToTable("crm_users");
            e.HasKey(x => x.CrmId);
            e.Property(x => x.UserName).HasMaxLength(200);
            e.Property(x => x.FullName).HasMaxLength(300);
            e.Property(x => x.Email).HasMaxLength(300);
            e.Property(x => x.EmployeeCode).HasMaxLength(100);
            e.Property(x => x.DepartmentCode).HasMaxLength(100);
            e.Property(x => x.Roles).HasMaxLength(1000);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasIndex(x => x.DepartmentCode);
        });

        b.Entity<CrmDepartment>(e =>
        {
            e.ToTable("crm_departments");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.ParentCode).HasMaxLength(100);
            e.Property(x => x.Path).HasMaxLength(1000);
            e.Property(x => x.Hash).HasMaxLength(64);
        });

        b.Entity<CrmProject>(e =>
        {
            e.ToTable("crm_projects");
            e.HasKey(x => x.CrmId);
            e.Property(x => x.Code).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(500);
            e.Property(x => x.CustomerName).HasMaxLength(500);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.SummaryHash).HasMaxLength(64);
            e.Ignore(x => x.IsRunning);
            e.HasMany(x => x.Members).WithOne().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.WbsNodes).WithOne().HasForeignKey(n => n.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.Code);
            e.HasIndex(x => x.LeaderId);
        });

        b.Entity<CrmProjectMember>(e =>
        {
            e.ToTable("crm_project_members");
            e.HasKey(x => new { x.ProjectId, x.UserId, x.Role });
            e.Property(x => x.Role).HasMaxLength(100);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<CrmWbsNode>(e =>
        {
            e.ToTable("crm_wbs_nodes");
            e.HasKey(x => x.CrmId);
            e.Property(x => x.Code).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(500);
            e.Property(x => x.Type).HasMaxLength(50);
            e.Property(x => x.Status).HasMaxLength(50);
            e.Property(x => x.ScheduleHealth).HasMaxLength(50);
            e.Property(x => x.AssigneeIds).HasMaxLength(4000);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Ignore(x => x.IsOpen);
            e.Ignore(x => x.AssigneeIdList);
            e.HasIndex(x => new { x.PicId, x.Status, x.PlannedEnd });
            e.HasIndex(x => x.ProjectId);
        });

        b.Entity<SyncRun>(e =>
        {
            e.ToTable("sync_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); // id do ứng dụng tạo (UUIDv7)
            e.Property(x => x.Kind).HasMaxLength(50);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.CorrelationId).HasMaxLength(50);
            e.HasMany(x => x.Errors).WithOne().HasForeignKey(x => x.SyncRunId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Kind, x.StartedAtUtc });
        });

        b.Entity<SyncError>(e =>
        {
            e.ToTable("sync_errors");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Endpoint).HasMaxLength(500);
            e.Property(x => x.ErrorCode).HasMaxLength(100);
            e.Property(x => x.Message).HasMaxLength(1000);
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.ActorType).HasMaxLength(20);
            e.Property(x => x.ActorId).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.TargetType).HasMaxLength(100);
            e.Property(x => x.TargetId).HasMaxLength(100);
            e.Property(x => x.Outcome).HasMaxLength(50);
            e.Property(x => x.CorrelationId).HasMaxLength(50);
            e.HasIndex(x => x.OccurredAtUtc);
        });

        b.Entity<InboundMessage>(e =>
        {
            e.ToTable("inbound_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Channel).HasMaxLength(30);
            e.Property(x => x.EventKey).HasMaxLength(200);
            e.Property(x => x.EventName).HasMaxLength(100);
            e.Property(x => x.ChatId).HasMaxLength(200);
            e.Property(x => x.SenderName).HasMaxLength(200);
            e.Property(x => x.Text).HasMaxLength(2000);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.Channel, x.EventKey }).IsUnique();
            e.HasIndex(x => x.ReceivedAtUtc);
        });

        b.Entity<ChannelBinding>(e =>
        {
            e.ToTable("channel_bindings");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Channel).HasMaxLength(30);
            e.Property(x => x.ChatId).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Ignore(x => x.IsActive);
            e.HasIndex(x => new { x.Channel, x.ChatId });
        });

        b.Entity<LinkCode>(e =>
        {
            e.ToTable("link_codes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Channel).HasMaxLength(30);
            e.Property(x => x.CodeHash).HasMaxLength(128);
            e.Property(x => x.ConsumedByChatId).HasMaxLength(200);
        });

        b.Entity<Notification>(e =>
        {
            e.ToTable("notifications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.IdempotencyKey).HasMaxLength(300);
            e.Property(x => x.Category).HasMaxLength(50);
            e.Property(x => x.Channel).HasMaxLength(30);
            e.Property(x => x.ChatId).HasMaxLength(200);
            e.Property(x => x.Text).HasMaxLength(4000);
            e.Property(x => x.ProviderMessageId).HasMaxLength(200);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.Property(x => x.CorrelationId).HasMaxLength(50);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Priority).HasConversion<int>();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
            e.HasMany(x => x.Attempts).WithOne().HasForeignKey(a => a.NotificationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NotificationAttempt>(e =>
        {
            e.ToTable("notification_attempts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Result).HasMaxLength(20);
            e.Property(x => x.ErrorCode).HasMaxLength(50);
            e.Property(x => x.ErrorDetail).HasMaxLength(1000);
        });

        b.Entity<WorkflowExecution>(e =>
        {
            e.ToTable("workflow_executions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.WorkflowKey).HasMaxLength(50);
            e.Property(x => x.TriggerRef).HasMaxLength(100);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Summary).HasMaxLength(1000);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.WorkflowKey, x.TriggerRef }).IsUnique();
            e.HasIndex(x => x.StartedAtUtc);
        });

        b.Entity<ChangeSnapshot>(e =>
        {
            e.ToTable("change_snapshots");
            e.HasKey(x => new { x.Kind, x.ItemKey });
            e.Property(x => x.Kind).HasMaxLength(30);
            e.Property(x => x.ItemKey).HasMaxLength(200);
            e.Property(x => x.Value).HasMaxLength(500);
        });
    }
}
