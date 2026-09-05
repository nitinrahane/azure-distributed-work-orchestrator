using Orchestrator.Domain;
using TaskStatus = Orchestrator.Domain.TaskStatus;

namespace Orchestrator.Application;

public interface IIngressPublisher
{
    Task PublishAsync(SubmitJob command, CancellationToken cancellationToken);
}

public interface IIngressConsumer
{
    Task RunAsync(Func<SubmitJob, CancellationToken, Task> handler, CancellationToken cancellationToken);
}

public interface IWorkBroker
{
    Task EnqueueForSchedulingAsync(WorkTask task, CancellationToken cancellationToken);
    Task EnqueueForExecutionAsync(WorkTask task, CancellationToken cancellationToken);
    Task ConsumeSchedulingAsync(Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken);
    Task ConsumeExecutionAsync(WorkPriority priority, Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken);
}

public interface IJobStore
{
    Task<JobAccepted> CreateAsync(SubmitJob command, CancellationToken cancellationToken);
    Task<Job?> GetJobAsync(Guid jobId, CancellationToken cancellationToken);
    Task AddTasksAsync(IEnumerable<WorkTask> tasks, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<WorkTask>> GetReadyTasksAsync(int limit, CancellationToken cancellationToken);
    Task<bool> TryStartTaskAsync(Guid taskId, CancellationToken cancellationToken);
    Task MarkTaskAsync(Guid taskId, TaskStatus status, string? error, CancellationToken cancellationToken);
}

public interface IRateLimitCoordinator
{
    Task<bool> TryAcquireAsync(TenantPolicy policy, string connector, TimeSpan lease, CancellationToken cancellationToken);
    Task ReleaseAsync(string tenantId, string connector, CancellationToken cancellationToken);
}

public interface IClock { DateTimeOffset UtcNow { get; } }
public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }
