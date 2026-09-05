using System.Data;
using Dapper;
using Npgsql;
using Orchestrator.Application;
using Orchestrator.Domain;
using TaskStatus = Orchestrator.Domain.TaskStatus;

namespace Orchestrator.Infrastructure;

public sealed class PostgresJobStore(string connectionString) : IJobStore
{
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("select pg_advisory_lock(20260905)", cancellationToken: cancellationToken));
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(Schema, cancellationToken: cancellationToken));
        }
        finally
        {
            await connection.ExecuteAsync(new CommandDefinition("select pg_advisory_unlock(20260905)", cancellationToken: cancellationToken));
        }
    }

    public async Task<JobAccepted> CreateAsync(SubmitJob command, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var id = Guid.NewGuid();
        var inserted = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """insert into jobs(id, tenant_id, idempotency_key, status) values (@id,@tenantId,@key,'Accepted') on conflict (tenant_id,idempotency_key) do nothing returning id""",
            new { id, tenantId = command.TenantId, key = command.IdempotencyKey }, cancellationToken: cancellationToken));
        var jobId = inserted ?? await connection.QuerySingleAsync<Guid>(new CommandDefinition(
            "select id from jobs where tenant_id=@tenantId and idempotency_key=@key",
            new { tenantId = command.TenantId, key = command.IdempotencyKey }, cancellationToken: cancellationToken));
        return new JobAccepted(jobId, inserted is null, $"/jobs/{jobId}");
    }

    public async Task<Job?> GetJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        const string sql = """
            select j.id, j.tenant_id TenantId, j.idempotency_key IdempotencyKey, j.status, j.created_at CreatedAt,
                   count(t.id)::int TotalTasks,
                   count(t.id) filter (where t.status='Completed')::int CompletedTasks,
                   count(t.id) filter (where t.status='DeadLettered')::int FailedTasks
            from jobs j left join work_tasks t on t.job_id=j.id where j.id=@jobId group by j.id
            """;
        var row = await connection.QuerySingleOrDefaultAsync(sql, new { jobId });
        if (row is null) return null;
        return new Job((Guid)row.id, (string)row.tenantid, (string)row.idempotencykey,
            Enum.Parse<JobStatus>((string)row.status), (DateTimeOffset)row.createdat,
            (int)row.totaltasks, (int)row.completedtasks, (int)row.failedtasks);
    }

    public async Task AddTasksAsync(IEnumerable<WorkTask> tasks, CancellationToken cancellationToken)
    {
        var taskList = tasks.ToArray();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var task in taskList)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                insert into work_tasks(id,job_id,tenant_id,connector,resource,priority,status,depth,attempt,dependencies,available_at)
                values (@Id,@JobId,@TenantId,@Connector,@Resource,@Priority,@Status,@Depth,@Attempt,@Dependencies,@AvailableAt)
                on conflict (id) do nothing
                """, new { task.Id, task.JobId, task.TenantId, task.Connector, task.Resource, Priority = task.Priority.ToString(), Status = task.Status.ToString(), task.Depth, task.Attempt, Dependencies = task.Dependencies.ToArray(), task.AvailableAt }, transaction, cancellationToken: cancellationToken));
        }
        var jobIds = taskList.Select(x => x.JobId).Distinct().ToArray();
        await connection.ExecuteAsync(new CommandDefinition("update jobs set status='Running' where id=any(@jobIds) and status not in ('Cancelled','Failed')", new { jobIds }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<WorkTask>> GetReadyTasksAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<TaskRow>(new CommandDefinition("""
            select id,job_id JobId,tenant_id TenantId,connector,resource,priority,status,depth,attempt,dependencies,available_at AvailableAt
            from work_tasks where status in ('Ready','RetryScheduled') and available_at <= now()
            order by available_at limit @limit
            """, new { limit }, cancellationToken: cancellationToken));
        return rows.Select(ToDomain).ToArray();
    }

    public async Task<bool> TryStartTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.ExecuteAsync(new CommandDefinition("""
            update work_tasks set status='Running', updated_at=now()
            where id=@taskId and status in ('Ready','RetryScheduled')
            """, new { taskId }, cancellationToken: cancellationToken)) == 1;
    }

    public async Task MarkTaskAsync(Guid taskId, TaskStatus status, string? error, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition("""
            update work_tasks set status=@status, last_error=@error, updated_at=now(), attempt=attempt+case when @status='RetryScheduled' then 1 else 0 end where id=@taskId;
            update jobs j set status=case
              when not exists(select 1 from work_tasks t where t.job_id=j.id and t.status not in ('Completed','DeadLettered','Cancelled'))
                then case when exists(select 1 from work_tasks t where t.job_id=j.id and t.status='DeadLettered') then 'PartiallyCompleted' else 'Completed' end
              else 'Running' end
            where j.id=(select job_id from work_tasks where id=@taskId);
            """, new { taskId, status = status.ToString(), error }, cancellationToken: cancellationToken));
    }

    private static WorkTask ToDomain(TaskRow row) => new(row.Id, row.JobId, row.TenantId, row.Connector, row.Resource,
        Enum.Parse<WorkPriority>(row.Priority), Enum.Parse<TaskStatus>(row.Status), row.Depth, row.Attempt,
        row.Dependencies ?? [], row.AvailableAt);

    private sealed record TaskRow(Guid Id, Guid JobId, string TenantId, string Connector, string Resource, string Priority,
        string Status, int Depth, int Attempt, Guid[]? Dependencies, DateTimeOffset AvailableAt);

    private const string Schema = """
        create table if not exists jobs(
          id uuid primary key, tenant_id text not null, idempotency_key text not null, status text not null,
          created_at timestamptz not null default now(), unique(tenant_id,idempotency_key));
        create table if not exists work_tasks(
          id uuid primary key, job_id uuid not null references jobs(id), tenant_id text not null, connector text not null,
          resource text not null, priority text not null, status text not null, depth int not null, attempt int not null,
          dependencies uuid[] not null default '{}', available_at timestamptz not null, last_error text null,
          updated_at timestamptz not null default now());
        create index if not exists ix_work_tasks_ready on work_tasks(status,available_at);
        create table if not exists inbox_receipts(message_id text primary key, received_at timestamptz not null default now());
        create table if not exists outbox_messages(id uuid primary key, topic text not null, payload jsonb not null,
          occurred_at timestamptz not null default now(), dispatched_at timestamptz null);
        """;
}
