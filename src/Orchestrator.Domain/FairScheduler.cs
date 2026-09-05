namespace Orchestrator.Domain;

/// <summary>Deterministic weighted deficit round-robin with bounded urgent preference.</summary>
public sealed class FairScheduler
{
    private readonly Dictionary<string, int> _deficits = new(StringComparer.Ordinal);
    private int _urgentBurst;

    public WorkTask? SelectNext(
        IReadOnlyCollection<WorkTask> candidates,
        IReadOnlyDictionary<string, TenantPolicy> policies,
        int maxUrgentBurst = 4)
    {
        var now = DateTimeOffset.UtcNow;
        var runnable = candidates.Where(x =>
            (x.Status is TaskStatus.Ready or TaskStatus.Pending or TaskStatus.RetryScheduled) && x.AvailableAt <= now).ToArray();
        if (runnable.Length == 0) return null;

        var hasNormal = runnable.Any(x => x.Priority == WorkPriority.Normal);
        var priority = runnable.Any(x => x.Priority == WorkPriority.Urgent) && (!hasNormal || _urgentBurst < maxUrgentBurst)
            ? WorkPriority.Urgent
            : WorkPriority.Normal;

        var tenants = runnable.Where(x => x.Priority == priority)
            .Select(x => x.TenantId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        foreach (var tenant in tenants)
        {
            var quantum = policies.TryGetValue(tenant, out var policy) ? policy.Weight : 1;
            _deficits[tenant] = _deficits.GetValueOrDefault(tenant) + quantum;
        }

        var selectedTenant = tenants.OrderByDescending(t => _deficits.GetValueOrDefault(t)).ThenBy(t => t, StringComparer.Ordinal).First();
        _deficits[selectedTenant]--;
        _urgentBurst = priority == WorkPriority.Urgent ? _urgentBurst + 1 : 0;

        return runnable.Where(x => x.Priority == priority && x.TenantId == selectedTenant)
            .OrderBy(x => x.AvailableAt).ThenBy(x => x.Id).First();
    }
}

public static class RetryPolicy
{
    public static TimeSpan Backoff(int attempt, TimeSpan? baseDelay = null, int jitterMilliseconds = 250)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        var baseline = baseDelay ?? TimeSpan.FromSeconds(2);
        var cappedPower = Math.Min(attempt, 8);
        var deterministicJitter = Math.Abs(HashCode.Combine(attempt, 2026)) % Math.Max(jitterMilliseconds, 1);
        return TimeSpan.FromMilliseconds(baseline.TotalMilliseconds * Math.Pow(2, cappedPower) + deterministicJitter);
    }
}
