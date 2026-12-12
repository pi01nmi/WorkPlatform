using WorkPlatform.Domain.Crm;

namespace WorkPlatform.Tests;

public class DomainTests
{
    [Theory]
    [InlineData("Completed", "Running", null, true)]   // hồ sơ đăng ký đã duyệt, dự án vẫn chạy
    [InlineData("Completed", "Completed", null, false)]
    [InlineData("Completed", "Cancelled", null, false)]
    [InlineData("Completed", null, "Executing", true)]
    [InlineData("Completed", null, "Finished", false)]
    public void IsRunning_uses_execution_fields_not_registration_status(string reg, string? exec, string? bucket, bool expected)
    {
        var p = new CrmProject { RegistrationStatus = reg, ExecutionStatus = exec, LifecycleBucket = bucket };
        Assert.Equal(expected, p.IsRunning);
    }

    [Fact]
    public void Wbs_overdue_and_assignment_rules()
    {
        var me = Guid.NewGuid();
        var today = new DateOnly(2026, 12, 9);
        var node = new CrmWbsNode { Status = "InProgress", PlannedEnd = today.AddDays(-1), AssigneeIds = $"{Guid.NewGuid()};{me}" };

        Assert.True(node.IsOverdue(today));
        Assert.True(node.IsAssignedTo(me));

        node.Status = "Completed";
        Assert.False(node.IsOverdue(today));
        node.Status = "InProgress";
        node.PlannedEnd = today;
        Assert.False(node.IsOverdue(today)); // đến hạn hôm nay chưa tính là quá hạn
    }
}
