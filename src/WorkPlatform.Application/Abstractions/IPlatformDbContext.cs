using WorkPlatform.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using WorkPlatform.Domain.Audit;
using WorkPlatform.Domain.Crm;
using WorkPlatform.Domain.Messaging;
using WorkPlatform.Domain.Notifications;
using WorkPlatform.Domain.Sync;

namespace WorkPlatform.Application.Abstractions;

public interface IPlatformDbContext
{
    DbSet<CrmUser> CrmUsers { get; }
    DbSet<CrmDepartment> CrmDepartments { get; }
    DbSet<CrmProject> CrmProjects { get; }
    DbSet<CrmProjectMember> CrmProjectMembers { get; }
    DbSet<CrmWbsNode> CrmWbsNodes { get; }
    DbSet<SyncRun> SyncRuns { get; }
    DbSet<SyncError> SyncErrors { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<InboundMessage> InboundMessages { get; }
    DbSet<ChannelBinding> ChannelBindings { get; }
    DbSet<LinkCode> LinkCodes { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<NotificationAttempt> NotificationAttempts { get; }
    DbSet<WorkflowExecution> WorkflowExecutions { get; }
    DbSet<ChangeSnapshot> ChangeSnapshots { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
