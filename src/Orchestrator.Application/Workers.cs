using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orchestrator.Domain;
using TaskStatus = Orchestrator.Domain.TaskStatus;

namespace Orchestrator.Application;

public sealed class IngressWorker(IIngressConsumer consumer, IJobStore store, IWorkBroker broker, IClock clock, ILogger<IngressWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => consumer.RunAsync(HandleAsync, stoppingToken);

    private async Task HandleAsync(SubmitJob command, CancellationToken cancellationToken)
    {
        using var activity = Telemetry.Source.StartActivity("ingress.normalize", ActivityKind.Consumer);
        activity?.SetTag("tenant.id", command.TenantId);
        var accepted = await store.CreateAsync(command, cancellationToken);
        var tasks = TaskFactory.From(command, accepted.JobId, clock.UtcNow).ToArray();
        await store.AddTasksAsync(tasks, cancellationToken);
        foreach (var task in tasks) await broker.EnqueueForSchedulingAsync(task, cancellationToken);
        logger.LogInformation("Normalized job {JobId} for tenant {TenantId} into {TaskCount} tasks", accepted.JobId, command.TenantId, tasks.Length);
    }
}

public sealed class SchedulerWorker(IWorkBroker broker, IRateLimitCoordinator rateLimits, ILogger<SchedulerWorker> logger) : BackgroundService
{
    private readonly Channel<WorkTask> _pending = Channel.CreateBounded<WorkTask>(new BoundedChannelOptions(5_000)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });
    private readonly FairScheduler _scheduler = new();
    private static readonly IReadOnlyDictionary<string, TenantPolicy> Policies = new Dictionary<string, TenantPolicy>(StringComparer.Ordinal)
    {
        ["tenant-a"] = new("tenant-a", 20, TimeSpan.FromSeconds(10), 4, 1),
        ["tenant-b"] = new("tenant-b", 40, TimeSpan.FromSeconds(10), 6, 2),
        ["tenant-c"] = new("tenant-c", 10, TimeSpan.FromSeconds(10), 2, 1)
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consume = broker.ConsumeSchedulingAsync((task, ct) => _pending.Writer.WriteAsync(task, ct).AsTask(), stoppingToken);
        var schedule = ScheduleAsync(stoppingToken);
        await Task.WhenAll(consume, schedule);
    }

    private async Task ScheduleAsync(CancellationToken cancellationToken)
    {
        var buffer = new List<WorkTask>(512);
        while (!cancellationToken.IsCancellationRequested)
        {
            while (buffer.Count < 512 && _pending.Reader.TryRead(out var item)) buffer.Add(item);
            if (buffer.Count == 0)
            {
                buffer.Add(await _pending.Reader.ReadAsync(cancellationToken));
                continue;
            }

            var next = _scheduler.SelectNext(buffer, Policies);
            if (next is null) { await Task.Delay(50, cancellationToken); continue; }
            var policy = Policies.GetValueOrDefault(next.TenantId) ?? new TenantPolicy(next.TenantId, 10, TimeSpan.FromSeconds(10), 2);
            if (!await rateLimits.TryAcquireAsync(policy, next.Connector, TimeSpan.FromMinutes(2), cancellationToken))
            {
                await Task.Delay(25, cancellationToken);
                continue;
            }

            buffer.Remove(next);
            await broker.EnqueueForExecutionAsync(next, cancellationToken);
            Telemetry.Dispatched.Add(1, new KeyValuePair<string, object?>("priority", next.Priority.ToString()));
            logger.LogInformation("Dispatched task {TaskId} for tenant {TenantId} with {Priority} priority", next.Id, next.TenantId, next.Priority);
        }
    }
}

public sealed class ExecutionWorker(IWorkBroker broker, IJobStore store, IRateLimitCoordinator rateLimits, IClock clock, ILogger<ExecutionWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        broker.ConsumeExecutionAsync(WorkPriority.Urgent, HandleAsync, stoppingToken),
        broker.ConsumeExecutionAsync(WorkPriority.Normal, HandleAsync, stoppingToken));

    private async Task HandleAsync(WorkTask task, CancellationToken cancellationToken)
    {
        using var activity = Telemetry.Source.StartActivity("connector.execute", ActivityKind.Consumer);
        activity?.SetTag("tenant.id", task.TenantId);
        activity?.SetTag("work.priority", task.Priority.ToString());
        if (!await store.TryStartTaskAsync(task.Id, cancellationToken))
        {
            logger.LogInformation("Skipped duplicate or stale delivery for task {TaskId}", task.Id);
            await rateLimits.ReleaseAsync(task.TenantId, task.Connector, cancellationToken);
            return;
        }
        try
        {
            await Task.Delay(Random.Shared.Next(40, 180), cancellationToken);
            if (task.Resource.Contains("poison", StringComparison.OrdinalIgnoreCase))
            {
                await store.MarkTaskAsync(task.Id, TaskStatus.DeadLettered, "Synthetic non-retryable connector response", cancellationToken);
                Telemetry.DeadLettered.Add(1);
                return;
            }
            if (task.Resource.Contains("transient", StringComparison.OrdinalIgnoreCase) && task.Attempt < 2)
            {
                var retry = task with { Attempt = task.Attempt + 1, Status = TaskStatus.RetryScheduled, AvailableAt = clock.UtcNow + RetryPolicy.Backoff(task.Attempt) };
                await store.MarkTaskAsync(task.Id, TaskStatus.RetryScheduled, "Synthetic retryable connector response", cancellationToken);
                await Task.Delay(RetryPolicy.Backoff(task.Attempt), cancellationToken);
                await broker.EnqueueForSchedulingAsync(retry, cancellationToken);
                Telemetry.Retried.Add(1);
                return;
            }

            await store.MarkTaskAsync(task.Id, TaskStatus.Completed, null, cancellationToken);
            if (task.Resource.EndsWith("/expand", StringComparison.OrdinalIgnoreCase))
            {
                var children = TaskFactory.Children(task, [$"{task.Resource}/child-1", $"{task.Resource}/child-2"], 2, clock.UtcNow).ToArray();
                await store.AddTasksAsync(children, cancellationToken);
                foreach (var child in children) await broker.EnqueueForSchedulingAsync(child, cancellationToken);
            }
            logger.LogInformation("Completed task {TaskId} for tenant {TenantId}", task.Id, task.TenantId);
        }
        finally { await rateLimits.ReleaseAsync(task.TenantId, task.Connector, cancellationToken); }
    }
}

public static class Telemetry
{
    public const string ServiceName = "AzureDistributedWorkOrchestrator";
    public static readonly ActivitySource Source = new(ServiceName);
    private static readonly System.Diagnostics.Metrics.Meter Meter = new(ServiceName);
    public static readonly System.Diagnostics.Metrics.Counter<long> Dispatched = Meter.CreateCounter<long>("orchestrator.tasks.dispatched");
    public static readonly System.Diagnostics.Metrics.Counter<long> Retried = Meter.CreateCounter<long>("orchestrator.tasks.retried");
    public static readonly System.Diagnostics.Metrics.Counter<long> DeadLettered = Meter.CreateCounter<long>("orchestrator.tasks.deadlettered");
}
