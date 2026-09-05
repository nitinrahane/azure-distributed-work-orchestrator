using Orchestrator.Application;
using Orchestrator.Domain;
using OrchestratorTaskFactory = Orchestrator.Application.TaskFactory;

namespace Orchestrator.Domain.Tests;

public sealed class DomainPolicyTests
{
    [Fact]
    public void Task_ids_are_deterministic_for_idempotent_replay()
    {
        var jobId = Guid.NewGuid();
        var command = new SubmitJob("tenant-a", "same-key", "catalog", ["one", "two"]);
        Assert.Equal(OrchestratorTaskFactory.From(command, jobId, DateTimeOffset.UnixEpoch).Select(x => x.Id),
            OrchestratorTaskFactory.From(command, jobId, DateTimeOffset.UnixEpoch).Select(x => x.Id));
    }

    [Fact]
    public void Recursive_expansion_respects_depth_guard()
    {
        var parent = OrchestratorTaskFactory.From(new SubmitJob("tenant-a", "key", "catalog", ["root"]), Guid.NewGuid(), DateTimeOffset.UnixEpoch).Single()
            with
        { Depth = 2 };
        Assert.Empty(OrchestratorTaskFactory.Children(parent, ["child"], 2, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Retry_backoff_is_exponential_and_bounded()
    {
        Assert.True(RetryPolicy.Backoff(3) > RetryPolicy.Backoff(2));
        Assert.True(RetryPolicy.Backoff(50) < TimeSpan.FromMinutes(10));
    }
}
