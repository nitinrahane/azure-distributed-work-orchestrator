using Orchestrator.Domain;
using TaskStatus = Orchestrator.Domain.TaskStatus;

namespace Orchestrator.Domain.Tests;

public sealed class FairSchedulerTests
{
    [Fact]
    public void Normal_work_is_not_starved_by_urgent_burst()
    {
        var scheduler = new FairScheduler();
        var candidates = new[]
        {
            Task("tenant-a", WorkPriority.Urgent, 1),
            Task("tenant-a", WorkPriority.Urgent, 2),
            Task("tenant-a", WorkPriority.Urgent, 3),
            Task("tenant-a", WorkPriority.Urgent, 4),
            Task("tenant-a", WorkPriority.Urgent, 5),
            Task("tenant-b", WorkPriority.Normal, 6)
        };
        var selected = Enumerable.Range(0, 5).Select(_ => scheduler.SelectNext(candidates, Policies, 4)).ToArray();
        Assert.Equal(WorkPriority.Normal, selected[4]!.Priority);
    }

    [Fact]
    public void Weighted_tenant_receives_more_dispatch_opportunities()
    {
        var scheduler = new FairScheduler();
        var candidates = Enumerable.Range(0, 20).SelectMany(i => new[]
        {
            Task("tenant-a", WorkPriority.Normal, i * 2), Task("tenant-b", WorkPriority.Normal, i * 2 + 1)
        }).ToArray();
        var selected = Enumerable.Range(0, 12).Select(_ => scheduler.SelectNext(candidates, Policies)!.TenantId).ToArray();
        Assert.True(selected.Count(x => x == "tenant-b") > selected.Count(x => x == "tenant-a"));
    }

    [Fact]
    public void Due_retry_is_runnable_but_future_retry_is_not()
    {
        var scheduler = new FairScheduler();
        var due = Task("tenant-a", WorkPriority.Normal, 1) with
        {
            Status = TaskStatus.RetryScheduled,
            AvailableAt = DateTimeOffset.UtcNow.AddSeconds(-1)
        };
        var future = Task("tenant-b", WorkPriority.Normal, 2) with
        {
            Status = TaskStatus.RetryScheduled,
            AvailableAt = DateTimeOffset.UtcNow.AddMinutes(1)
        };

        Assert.Equal(due.Id, scheduler.SelectNext([due, future], Policies)!.Id);
    }

    private static readonly IReadOnlyDictionary<string, TenantPolicy> Policies = new Dictionary<string, TenantPolicy>
    {
        ["tenant-a"] = new("tenant-a", 10, TimeSpan.FromSeconds(1), 2, 1),
        ["tenant-b"] = new("tenant-b", 10, TimeSpan.FromSeconds(1), 2, 3)
    };

    private static WorkTask Task(string tenant, WorkPriority priority, int ordinal) => new(
        Guid.Parse($"00000000-0000-0000-0000-{ordinal:D12}"), Guid.Empty, tenant, "demo", $"resource-{ordinal}",
        priority, TaskStatus.Ready, 0, 0, [], DateTimeOffset.UnixEpoch.AddSeconds(ordinal));
}
