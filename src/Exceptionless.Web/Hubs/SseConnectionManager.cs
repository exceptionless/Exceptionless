using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Threading.Channels;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Utility;
using Foundatio.Serializer;

namespace Exceptionless.Web.Hubs;

/// <summary>
/// Owns this replica's server-sent event streams. Streams carry the same JSON messages as the WebSocket transport.
/// </summary>
public sealed class SseConnectionManager : IDisposable
{
    internal const string KeepAliveMessage = "{}";
    internal const int MaxPendingMessages = 1000;
    internal static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<string, Connection> _connections = new();
    private readonly IConnectionMapping _connectionMapping;
    private readonly ITextSerializer _serializer;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _keepAliveTimer;

    public SseConnectionManager(IConnectionMapping connectionMapping, ITextSerializer serializer, TimeProvider timeProvider)
    {
        _connectionMapping = connectionMapping;
        _serializer = serializer;
        _timeProvider = timeProvider;
        _keepAliveTimer = timeProvider.CreateTimer(_ => KeepAlive(), null, KeepAliveInterval, KeepAliveInterval);
    }

    /// <summary>
    /// Streams the user's messages until the caller cancels, the credentials expire or the connection is closed.
    /// A client that stops reading is dropped with <paramref name="abort" />.
    /// </summary>
    public async IAsyncEnumerable<string> StreamAsync(ClaimsPrincipal user, DateTimeOffset expiresUtc, Action abort, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string connectionId = Guid.NewGuid().ToString("N");
        string? userId = user.GetUserId();
        var organizationIds = new ConcurrentBag<string>(user.GetOrganizationIds());
        var messages = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxPendingMessages) { SingleReader = true });

        _connections[connectionId] = new Connection(messages.Writer, expiresUtc, abort, organizationIds);
        // Closing completes the channel, so the response ends normally instead of failing with a cancellation error.
        await using var closeOnCancel = cancellationToken.Register(() => Close(connectionId));

        try
        {
            foreach (string organizationId in organizationIds)
                await _connectionMapping.GroupAddAsync(organizationId, connectionId);

            if (userId is not null)
                await _connectionMapping.UserIdAddAsync(userId, connectionId);

            // Opens the stream only once it is registered, so a client that refetches on open can't miss a change.
            yield return KeepAliveMessage;

            await foreach (string message in messages.Reader.ReadAllAsync(CancellationToken.None))
                yield return message;
        }
        finally
        {
            Close(connectionId);

            // Started together, so one that fails doesn't skip the others.
            var removals = organizationIds.Select(organizationId => _connectionMapping.GroupRemoveAsync(organizationId, connectionId)).ToList();
            if (userId is not null)
                removals.Add(_connectionMapping.UserIdRemoveAsync(userId, connectionId));

            await Task.WhenAll(removals);
        }
    }

    /// <summary>
    /// Records an organization the user joined while connected, so the stream leaves its group when it ends.
    /// Returns <c>false</c> when this replica does not own the connection.
    /// </summary>
    public bool AddOrganization(string connectionId, string organizationId)
    {
        if (!_connections.TryGetValue(connectionId, out var connection))
            return false;

        connection.OrganizationIds.Add(organizationId);
        return true;
    }

    /// <summary>
    /// Queues a message for the given connections. Connections owned by other replicas are ignored.
    /// </summary>
    public void Send(IEnumerable<string> connectionIds, object message)
    {
        string? data = null;
        foreach (string connectionId in connectionIds)
        {
            if (_connections.TryGetValue(connectionId, out var connection))
                Send(connectionId, connection, data ??= _serializer.SerializeToString(message));
        }
    }

    public void SendToAll(object message)
    {
        Send(_connections.Keys, message);
    }

    public void Close(string connectionId)
    {
        if (_connections.TryRemove(connectionId, out var connection))
            connection.Messages.TryComplete();
    }

    public void Dispose()
    {
        _keepAliveTimer.Dispose();
    }

    internal void KeepAlive()
    {
        var utcNow = _timeProvider.GetUtcNow();
        foreach (var (connectionId, connection) in _connections)
        {
            if (connection.ExpiresUtc <= utcNow)
                Close(connectionId);
            else
                Send(connectionId, connection, KeepAliveMessage);
        }
    }

    private void Send(string connectionId, Connection connection, string data)
    {
        // Drop a client this far behind instead of buffering without limit. It refetches when it reconnects.
        if (!connection.Messages.TryWrite(data) && _connections.TryRemove(connectionId, out _))
        {
            connection.Abort();
            connection.Messages.TryComplete();
        }
    }

    private sealed record Connection(ChannelWriter<string> Messages, DateTimeOffset ExpiresUtc, Action Abort, ConcurrentBag<string> OrganizationIds);
}
