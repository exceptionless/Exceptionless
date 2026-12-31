using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Foundatio.Serializer;

namespace Exceptionless.Web.Hubs;

/// <summary>
/// Owns this replica's server-sent event streams. Streams carry the same JSON messages as the WebSocket transport.
/// </summary>
public sealed class SseConnectionManager : IDisposable
{
    internal const string KeepAliveMessage = "{}";
    internal const int MaxPendingMessages = 1000;
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);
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
    /// A client that stops reading is dropped with <paramref name="abort" />. The stream ends before its first message when
    /// <paramref name="isAccessCurrentAsync" /> finds that the user's session or organizations changed while it was registered.
    /// </summary>
    public IAsyncEnumerable<string> StreamAsync(string userId, IReadOnlyCollection<string> organizationIds, DateTimeOffset expiresUtc, Func<Task<bool>> isAccessCurrentAsync, Action abort, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(organizationIds);
        ArgumentNullException.ThrowIfNull(isAccessCurrentAsync);
        ArgumentNullException.ThrowIfNull(abort);

        // Separate because an iterator would check its arguments only once the first message is read.
        return ReadMessagesAsync(userId, organizationIds, expiresUtc, isAccessCurrentAsync, abort, cancellationToken);
    }

    private async IAsyncEnumerable<string> ReadMessagesAsync(string userId, IReadOnlyCollection<string> organizationIds, DateTimeOffset expiresUtc, Func<Task<bool>> isAccessCurrentAsync, Action abort, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string connectionId = Guid.NewGuid().ToString("N");
        var messages = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxPendingMessages) { SingleReader = true });

        // Not disposed, because a close on another thread may still start the timeout.
        var closeTimeout = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _timeProvider);
        // Unregistered when the stream ends, so a finished stream is never aborted.
        await using var abortOnTimeout = closeTimeout.Token.Register(abort);

        var connection = new Connection(messages.Writer, expiresUtc, abort, closeTimeout, new ConcurrentBag<string>(organizationIds));
        _connections[connectionId] = connection;
        // Closing completes the channel, so the response ends normally instead of failing with a cancellation error.
        await using var closeOnCancel = cancellationToken.Register(() => Close(connectionId));

        try
        {
            foreach (string organizationId in organizationIds)
                await _connectionMapping.GroupAddAsync(organizationId, connectionId);

            await _connectionMapping.UserIdAddAsync(userId, connectionId);

            // The broker couldn't apply a logout or membership change to this stream until now.
            if (!await isAccessCurrentAsync())
                yield break;

            // Opens the stream only once it is registered, so a client that refetches on open can't miss a change.
            yield return KeepAliveMessage;

            await foreach (string message in messages.Reader.ReadAllAsync(CancellationToken.None))
                yield return message;
        }
        finally
        {
            Close(connectionId);

            // Started together, so one that fails doesn't skip the others.
            await Task.WhenAll([
                _connectionMapping.UserIdRemoveAsync(userId, connectionId),
                .. connection.OrganizationIds.Select(organizationId => _connectionMapping.GroupRemoveAsync(organizationId, connectionId))
            ]);
        }
    }

    /// <summary>
    /// Registers a stream for an organization its user joined while connected.
    /// Returns <c>false</c> when this replica does not own the connection.
    /// </summary>
    public async Task<bool> AddOrganizationAsync(string connectionId, string organizationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentException.ThrowIfNullOrEmpty(organizationId);

        if (!_connections.TryGetValue(connectionId, out var connection))
            return false;

        connection.OrganizationIds.Add(organizationId);
        await _connectionMapping.GroupAddAsync(organizationId, connectionId);

        // A stream that ended in the meantime may have unregistered too early.
        if (!_connections.ContainsKey(connectionId))
            await _connectionMapping.GroupRemoveAsync(organizationId, connectionId);

        return true;
    }

    /// <summary>
    /// Queues a message for the given connections. Connections owned by other replicas are ignored.
    /// </summary>
    public void Send(IEnumerable<string> connectionIds, object message)
    {
        ArgumentNullException.ThrowIfNull(connectionIds);
        ArgumentNullException.ThrowIfNull(message);

        string? data = null;
        foreach (string connectionId in connectionIds)
        {
            if (_connections.TryGetValue(connectionId, out var connection))
                Send(connectionId, connection, data ??= _serializer.SerializeToString(message));
        }
    }

    public void SendToAll(object message)
    {
        ArgumentNullException.ThrowIfNull(message);

        Send(_connections.Keys, message);
    }

    public void Close(string connectionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);

        if (!_connections.TryRemove(connectionId, out var connection))
            return;

        // A client that stopped reading blocks the response, which would otherwise never see that the channel completed.
        connection.CloseTimeout.CancelAfter(CloseTimeout);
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
            if (connection.ExpiresUtc.IsBeforeOrEqual(utcNow))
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

    private sealed record Connection(ChannelWriter<string> Messages, DateTimeOffset ExpiresUtc, Action Abort, CancellationTokenSource CloseTimeout, ConcurrentBag<string> OrganizationIds);
}
