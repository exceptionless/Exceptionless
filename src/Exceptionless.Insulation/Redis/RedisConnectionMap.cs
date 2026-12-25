using Exceptionless.Core.Utility;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Exceptionless.Insulation.Redis;

/// <summary>
/// Shares each user's and organization's connections between servers. Every server also keeps a heartbeat and a record of
/// what it registered, so the remaining servers can clean up after one that was killed.
/// </summary>
public sealed class RedisConnectionMapping : IConnectionMapping, IDisposable
{
    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(1);

    // Mistaking a running server for a dead one loses live connections, so this is far longer than any late heartbeat or
    // difference between server clocks.
    internal static readonly TimeSpan DeadServerAge = TimeSpan.FromDays(1);

    private const string KeyPrefix = "Hub:";
    private const string ServersKey = "Hub:servers";
    private readonly string _serverId = Guid.NewGuid().ToString("N");
    private readonly IConnectionMultiplexer _muxer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly ITimer _heartbeatTimer;
    private volatile bool _hasRegistered;

    public RedisConnectionMapping(IConnectionMultiplexer muxer, TimeProvider timeProvider, ILogger<RedisConnectionMapping> logger)
    {
        _muxer = muxer;
        _timeProvider = timeProvider;
        _logger = logger;
        _heartbeatTimer = timeProvider.CreateTimer(_ => { _ = HeartbeatAsync(); }, null, HeartbeatInterval, HeartbeatInterval);
    }

    /// <summary>
    /// Registers a connection that this server owns. It is removed if this server dies.
    /// </summary>
    public async Task AddAsync(string key, string connectionId)
    {
        if (key is null)
            return;

        // Sent in this order so that a server killed part way through leaves nothing the others can't find.
        await Task.WhenAll(
            SetHeartbeatAsync(),
            Database.SetAddAsync(GetServerKey(_serverId), GetRegistration(key, connectionId)),
            Database.SetAddAsync(String.Concat(KeyPrefix, key), connectionId));
        _hasRegistered = true;
    }

    private IDatabase Database => _muxer.GetDatabase();

    public async Task<ICollection<string>> GetConnectionsAsync(string key)
    {
        if (key is null)
            return new List<string>();

        var values = await Database.SetMembersAsync(String.Concat(KeyPrefix, key));
        return values.Select(v => v.ToString()).ToList();
    }

    public async Task<int> GetConnectionCountAsync(string key)
    {
        if (key is null)
            return 0;

        return (int)await Database.SetLengthAsync(String.Concat(KeyPrefix, key));
    }

    public Task RemoveAsync(string key, string connectionId)
    {
        if (key is null)
            return Task.CompletedTask;

        return Task.WhenAll(
            Database.SetRemoveAsync(String.Concat(KeyPrefix, key), connectionId),
            Database.SetRemoveAsync(GetServerKey(_serverId), GetRegistration(key, connectionId)));
    }

    public void Dispose()
    {
        _heartbeatTimer.Dispose();
    }

    internal async Task HeartbeatAsync()
    {
        try
        {
            await SetHeartbeatAsync();

            long deadBefore = (_timeProvider.GetUtcNow() - DeadServerAge).ToUnixTimeSeconds();
            foreach (var serverId in await Database.SortedSetRangeByScoreAsync(ServersKey, stop: deadBefore))
                await RemoveServerAsync(serverId.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating connection registrations: {Message}", ex.Message);
        }
    }

    private async Task SetHeartbeatAsync()
    {
        // Read first, because the heartbeat of the first registration is expected to be new.
        bool hadRegistered = _hasRegistered;
        bool wasMissing = await Database.SortedSetAddAsync(ServersKey, _serverId, _timeProvider.GetUtcNow().ToUnixTimeSeconds());
        if (wasMissing && hadRegistered)
            _logger.LogWarning("Connection registrations of running server {ServerId} were removed: its open connections receive no messages until they reconnect", _serverId);
    }

    private async Task RemoveServerAsync(string serverId)
    {
        var registrations = await Database.SetMembersAsync(GetServerKey(serverId));
        await Task.WhenAll(registrations.Select(registration =>
        {
            string[] parts = registration.ToString().Split(':', 2);
            return Database.SetRemoveAsync(String.Concat(KeyPrefix, parts[1]), parts[0]);
        }));

        // The server is forgotten last so that the next heartbeat retries an interrupted cleanup.
        await Database.KeyDeleteAsync(GetServerKey(serverId));
        await Database.SortedSetRemoveAsync(ServersKey, serverId);
        if (registrations.Length > 0)
            _logger.LogInformation("Removed {RegistrationCount} connection registrations left by server {ServerId}", registrations.Length, serverId);
    }

    private static string GetServerKey(string serverId) => $"{KeyPrefix}server:{serverId}";

    private static string GetRegistration(string key, string connectionId) => $"{connectionId}:{key}";
}
