namespace Orchestrator.Domain;

public enum WorkPriority { Normal = 0, Urgent = 1 }
public enum JobStatus { Accepted, Running, Completed, PartiallyCompleted, Failed, Cancelled }
public enum TaskStatus { Pending, Blocked, Ready, Leased, Running, RetryScheduled, Completed, DeadLettered, Cancelled }

public sealed record TenantPolicy(
    string TenantId,
    int RequestsPerWindow,
    TimeSpan Window,
    int MaxConcurrency,
    int Weight = 1)
{
    public TenantPolicy Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(TenantId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(RequestsPerWindow);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Weight);
        return this;
    }
}

public sealed record Job(
    Guid Id,
    string TenantId,
    string IdempotencyKey,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    int TotalTasks,
    int CompletedTasks,
    int FailedTasks);

public sealed record WorkTask(
    Guid Id,
    Guid JobId,
    string TenantId,
    string Connector,
    string Resource,
    WorkPriority Priority,
    TaskStatus Status,
    int Depth,
    int Attempt,
    IReadOnlyCollection<Guid> Dependencies,
    DateTimeOffset AvailableAt)
{
    public bool IsRunnable(IReadOnlySet<Guid> completed) =>
        Status is TaskStatus.Pending or TaskStatus.Ready or TaskStatus.RetryScheduled &&
        AvailableAt <= DateTimeOffset.UtcNow && Dependencies.All(completed.Contains);
}

public sealed record SubmitJob(
    string TenantId,
    string IdempotencyKey,
    string Connector,
    IReadOnlyCollection<string> Resources,
    WorkPriority Priority = WorkPriority.Normal,
    int MaxDepth = 2);

public sealed record JobAccepted(Guid JobId, bool Duplicate, string StatusUrl);
public sealed record DispatchDecision(Guid TaskId, string TenantId, WorkPriority Priority, string Reason);
