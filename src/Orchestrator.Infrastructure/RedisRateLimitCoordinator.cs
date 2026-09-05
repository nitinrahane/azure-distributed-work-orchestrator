using Orchestrator.Application;
using Orchestrator.Domain;
using StackExchange.Redis;

namespace Orchestrator.Infrastructure;

public sealed class RedisRateLimitCoordinator(string connectionString) : IRateLimitCoordinator, IAsyncDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() => ConnectionMultiplexer.ConnectAsync(connectionString));
    private const string AcquireScript = """
        local now=tonumber(ARGV[1]); local window=tonumber(ARGV[2]); local quota=tonumber(ARGV[3]); local maxc=tonumber(ARGV[4]); local ttl=tonumber(ARGV[5]);
        redis.call('ZREMRANGEBYSCORE',KEYS[1],0,now-window); local used=redis.call('ZCARD',KEYS[1]); local active=tonumber(redis.call('GET',KEYS[2]) or '0');
        if used>=quota or active>=maxc then return 0 end
        redis.call('ZADD',KEYS[1],now,ARGV[6]); redis.call('PEXPIRE',KEYS[1],window); redis.call('INCR',KEYS[2]); redis.call('PEXPIRE',KEYS[2],ttl); return 1
        """;

    public async Task<bool> TryAcquireAsync(TenantPolicy policy, string connector, TimeSpan lease, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        policy.Validate();
        var db = (await _connection.Value).GetDatabase();
        var prefix = $"limit:{policy.TenantId}:{connector}";
        var result = await db.ScriptEvaluateAsync(AcquireScript,
            [(RedisKey)$"{prefix}:window", (RedisKey)$"{prefix}:active"],
            [(RedisValue)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (RedisValue)policy.Window.TotalMilliseconds,
             (RedisValue)policy.RequestsPerWindow, (RedisValue)policy.MaxConcurrency, (RedisValue)lease.TotalMilliseconds,
             (RedisValue)Guid.NewGuid().ToString("N")]);
        return (int)result == 1;
    }

    public async Task ReleaseAsync(string tenantId, string connector, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var db = (await _connection.Value).GetDatabase();
        const string release = "local n=tonumber(redis.call('GET',KEYS[1]) or '0'); if n>0 then return redis.call('DECR',KEYS[1]) else return 0 end";
        await db.ScriptEvaluateAsync(release, [(RedisKey)$"limit:{tenantId}:{connector}:active"]);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated) (await _connection.Value).Dispose();
    }
}
