using OpenPortal.Client;
using StackExchange.Redis;

internal sealed class RedisLogoutStore(IConnectionMultiplexer connection) : IOpenPortalLogoutStore
{
    private const string SetMaximum = """
        local current = redis.call('GET', KEYS[1])
        if not current or tonumber(current) < tonumber(ARGV[1]) then
          redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2])
        end
        return 1
        """;

    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken)
    {
        var stored = await connection.GetDatabase().StringGetAsync(Key(key)).WaitAsync(cancellationToken).ConfigureAwait(false);
        return (long?)stored;
    }

    public async Task SetLatestAsync(string key, long revokedAtUnixMilliseconds, TimeSpan retention, CancellationToken cancellationToken) =>
        await connection.GetDatabase().ScriptEvaluateAsync(SetMaximum, [Key(key)], [revokedAtUnixMilliseconds, (long)retention.TotalMilliseconds])
            .WaitAsync(cancellationToken).ConfigureAwait(false);

    private static RedisKey Key(string key) => "openportal-sample:revocation:" + key;
}
