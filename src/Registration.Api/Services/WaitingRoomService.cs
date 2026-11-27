using StackExchange.Redis;

namespace Registration.Api.Services;

public sealed class WaitingRoomService(IConnectionMultiplexer redis, IConfiguration configuration)
{
    private const string QueueKey = "waiting-room:queue";
    private const string ActiveKey = "waiting-room:active";
    private readonly IDatabase _database = redis.GetDatabase();
    private readonly int _maxActive = configuration.GetValue("WaitingRoom:MaxActive", 100);
    private readonly int _leaseSeconds = configuration.GetValue("WaitingRoom:LeaseSeconds", 180);

    public async Task<long> JoinAsync(string ticket)
    {
        await _database.SortedSetAddAsync(QueueKey, ticket, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return (await _database.SortedSetRankAsync(QueueKey, ticket) ?? 0) + 1;
    }

    public async Task<WaitingRoomState?> GetStateAsync(string ticket)
    {
        const string promoteScript = """
            local now = tonumber(ARGV[1])
            local max_active = tonumber(ARGV[2])
            local expires = tonumber(ARGV[3])
            redis.call('ZREMRANGEBYSCORE', KEYS[2], '-inf', now)
            if redis.call('ZSCORE', KEYS[2], ARGV[4]) then return {1, 0} end
            local rank = redis.call('ZRANK', KEYS[1], ARGV[4])
            if not rank then return {-1, 0} end
            local slots = max_active - redis.call('ZCARD', KEYS[2])
            for i = 1, slots do
                local next_ticket = redis.call('ZRANGE', KEYS[1], 0, 0)[1]
                if not next_ticket then break end
                redis.call('ZREM', KEYS[1], next_ticket)
                redis.call('ZADD', KEYS[2], expires, next_ticket)
            end
            if redis.call('ZSCORE', KEYS[2], ARGV[4]) then return {1, 0} end
            rank = redis.call('ZRANK', KEYS[1], ARGV[4])
            if not rank then return {-1, 0} end
            return {0, rank + 1}
            """;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = (RedisResult[]?)await _database.ScriptEvaluateAsync(
            promoteScript,
            new RedisKey[] { QueueKey, ActiveKey },
            new RedisValue[]
            {
                now,
                _maxActive,
                now + _leaseSeconds * 1000L,
                ticket
            });

        if (result is null || result.Length < 2)
            throw new InvalidOperationException("Waiting room returned an invalid state.");

        var admitted = (long)result[0] == 1;
        var position = (long)result[0] == 0 ? (long)result[1] : 0;
        return (long)result[0] < 0 ? null : new WaitingRoomState(admitted, position);
    }

    public async Task<bool> ConsumeAdmissionAsync(string ticket) =>
        await _database.SortedSetRemoveAsync(ActiveKey, ticket);
}

public sealed record WaitingRoomState(bool Admitted, long Position);
