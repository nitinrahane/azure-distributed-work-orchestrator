using Orchestrator.Domain;
using TaskStatus = Orchestrator.Domain.TaskStatus;

namespace Orchestrator.Application;

public static class TaskFactory
{
    public static IEnumerable<WorkTask> From(SubmitJob command, Guid jobId, DateTimeOffset now) =>
        command.Resources.Select((resource, index) => new WorkTask(
            DeterministicId(jobId, resource, index), jobId, command.TenantId, command.Connector, resource,
            command.Priority, TaskStatus.Ready, 0, 0, [], now));

    public static IEnumerable<WorkTask> Children(WorkTask parent, IEnumerable<string> resources, int maxDepth, DateTimeOffset now)
    {
        if (parent.Depth >= maxDepth) yield break;
        foreach (var pair in resources.Take(10).Select((resource, index) => (resource, index)))
        {
            yield return new WorkTask(
                DeterministicId(parent.Id, pair.resource, pair.index), parent.JobId, parent.TenantId,
                parent.Connector, pair.resource, parent.Priority, TaskStatus.Ready, parent.Depth + 1, 0, [parent.Id], now);
        }
    }

    private static Guid DeterministicId(Guid parent, string value, int ordinal)
    {
        Span<byte> bytes = stackalloc byte[16];
        parent.TryWriteBytes(bytes);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{parent}:{value}:{ordinal}"));
        for (var i = 0; i < 16; i++) bytes[i] ^= hash[i];
        return new Guid(bytes);
    }
}
