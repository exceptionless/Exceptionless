using Exceptionless.Core;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Web.Hubs;
using Foundatio.Messaging;
using Foundatio.Repositories.Models;
using Foundatio.Serializer;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class SseConnectionManagerTests : TestWithServices
{
    public SseConnectionManagerTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void AddConnection_NewConnection_CanLookupAndEnumerate()
    {
        // Arrange
        using var manager = CreateManager();
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "test-conn-1";

        // Act
        var connection = manager.AddConnection(connectionId, response, cts.Token);

        // Assert
        Assert.NotNull(connection);
        Assert.Same(connection, manager.GetConnectionById(connectionId));
        Assert.Equal(1, manager.ConnectionCount);
        Assert.Contains(connection, manager.GetAll());
    }

    [Fact]
    public async Task RemoveConnectionAsync_ExistingConnection_RemovesAndAborts()
    {
        // Arrange
        using var manager = CreateManager();
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "test-conn-2";
        var connection = manager.AddConnection(connectionId, response, cts.Token);

        // Act
        await manager.RemoveConnectionAsync(connectionId);

        // Assert
        Assert.Null(manager.GetConnectionById(connectionId));
        Assert.Equal(0, manager.ConnectionCount);
        Assert.True(connection.ConnectionAborted.IsCancellationRequested);
    }

    [Fact]
    public async Task RemoveConnectionAsync_UnknownConnection_DoesNothing()
    {
        // Arrange
        using var manager = CreateManager();

        // Act
        await manager.RemoveConnectionAsync("nonexistent");

        // Assert
        Assert.Equal(0, manager.ConnectionCount);
    }

    [Fact]
    public void SendMessage_ValidConnection_EnqueuesMessage()
    {
        // Arrange
        using var manager = CreateManager();
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "test-conn-3";
        manager.AddConnection(connectionId, response, cts.Token);

        // Act
        bool sent = manager.SendMessage(connectionId, new { type = "test", message = "hello" });

        // Assert
        Assert.True(sent);
    }

    [Fact]
    public void SendMessage_UnknownConnection_ReturnsFalse()
    {
        // Arrange
        using var manager = CreateManager();

        // Act
        bool sent = manager.SendMessage("missing", new { type = "test" });

        // Assert
        Assert.False(sent);
    }

    [Fact]
    public async Task SendMessage_AbortedConnection_ReturnsFalseAndRemoves()
    {
        // Arrange
        using var manager = CreateManager();
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "test-conn-4";
        manager.AddConnection(connectionId, response, cts.Token);

        await cts.CancelAsync();

        // Act
        bool sent = manager.SendMessage(connectionId, new { type = "test" });

        // Assert
        Assert.False(sent);
        // Connection should be cleaned up
        Assert.Null(manager.GetConnectionById(connectionId));
    }

    [Fact]
    public void SendMessageToAll_MultipleConnections_SendsToAll()
    {
        // Arrange
        using var manager = CreateManager();
        using var response1 = new FakeHttpResponse();
        using var response2 = new FakeHttpResponse();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        manager.AddConnection("conn-1", response1, cts1.Token);
        manager.AddConnection("conn-2", response2, cts2.Token);

        // Act
        manager.SendMessageToAll(new { type = "broadcast" });

        // Both connections should have received the message (enqueued)

        // Assert
        Assert.Equal(2, manager.ConnectionCount);
    }

    private SseConnectionManager CreateManager()
    {
        var options = new AppOptions { EnablePush = true };
        return new SseConnectionManager(options, GetService<ITextSerializer>(), Log);
    }
}

/// <summary>
/// Tests for MessageBusBroker using SSE connections.
/// </summary>
public sealed class SseBrokerTests : TestWithServices
{
    private readonly MessageBusBroker _broker;
    private readonly SseConnectionManager _connectionManager;
    private readonly PushConnectionRegistry _connectionRegistry;

    public SseBrokerTests(ITestOutputHelper output) : base(output)
    {
        _broker = GetService<MessageBusBroker>();
        _connectionManager = GetService<SseConnectionManager>();
        _connectionRegistry = GetService<PushConnectionRegistry>();
    }

    [Fact]
    public void CanDrop_UserMembershipChanged_ReturnsFalse()
    {
        // Arrange
        var message = new UserMembershipChanged
        {
            UserId = "membership-user",
            OrganizationId = "membership-organization",
            ChangeType = ChangeType.Removed
        };

        // Act
        bool canDrop = MessageBusBroker.CanDrop(message);

        // Assert
        Assert.False(canDrop);
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_ClosesConnectionsAndClearsMapping()
    {
        // Arrange
        const string userId = "test-user-id";
        const string organizationId = "test-org-id";
        using var response1 = new FakeHttpResponse();
        using var response2 = new FakeHttpResponse();
        using var unrelatedResponse = new FakeHttpResponse();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();
        using var ctsu = new CancellationTokenSource();

        string connId1 = "conn-auth-1";
        string connId2 = "conn-auth-2";
        string unrelatedConnId = "conn-unrelated";

        _connectionManager.AddConnection(connId1, response1, cts1.Token);
        _connectionManager.AddConnection(connId2, response2, cts2.Token);
        _connectionManager.AddConnection(unrelatedConnId, unrelatedResponse, ctsu.Token);
        Assert.True(_connectionRegistry.TryRegister(connId1, userId, "test-token-id", [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(connId2, userId, "test-token-id", [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(unrelatedConnId, "unrelated-user", "unrelated-token", [organizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "test-token-id",
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Connections should be removed

            // Assert
            Assert.Null(_connectionManager.GetConnectionById(connId1));
            Assert.Null(_connectionManager.GetConnectionById(connId2));
            Assert.NotNull(_connectionManager.GetConnectionById(unrelatedConnId));

            Assert.Empty(_connectionRegistry.GetUserConnections(userId));
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(unrelatedConnId);
            _connectionRegistry.Unregister(connId1);
            _connectionRegistry.Unregister(connId2);
            _connectionRegistry.Unregister(unrelatedConnId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_NonAuthTokenRemoved_DoesNotCloseConnections()
    {
        // Arrange
        const string userId = "test-user-id-2";
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "conn-nonauth";
        _connectionManager.AddConnection(connectionId, response, cts.Token);
        Assert.True(_connectionRegistry.TryRegister(connectionId, userId, "authentication-token", []));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "test-api-token-id",
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
            // IsAuthenticationToken intentionally omitted (defaults false)

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Connection should NOT be closed

            // Assert
            Assert.NotNull(_connectionManager.GetConnectionById(connectionId));
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(connectionId);
            _connectionRegistry.Unregister(connectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_OrganizationMessage_SentToGroupOnly()
    {
        // Arrange
        const string organizationId = "org-1";
        const string otherOrganizationId = "org-2";
        using var responseInOrganization = new FakeHttpResponse();
        using var responseOutsideOrganization = new FakeHttpResponse();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        string organizationConnectionId = "conn-in-org";
        string otherOrganizationConnectionId = "conn-out-org";

        _connectionManager.AddConnection(organizationConnectionId, responseInOrganization, cts1.Token);
        _connectionManager.AddConnection(otherOrganizationConnectionId, responseOutsideOrganization, cts2.Token);
        Assert.True(_connectionRegistry.TryRegister(organizationConnectionId, "user-in", "token-in", [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(otherOrganizationConnectionId, "user-out", "token-out", [otherOrganizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "stack-123",
                Type = "Stack",
                ChangeType = ChangeType.Saved
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            _connectionManager.SendMessage(otherOrganizationConnectionId, new { type = "DeliveryMarker" });
            await responseInOrganization.WaitForFlushesAsync(1, TestCancellationToken);
            await responseOutsideOrganization.WaitForFlushesAsync(1, TestCancellationToken);

            // Only the connection belonging to the organization should receive the message

            // Assert
            Assert.True(responseInOrganization.WrittenData.Length > 0, "The organization connection should receive the message");
            Assert.Contains("DeliveryMarker", responseOutsideOrganization.WrittenData);
            Assert.DoesNotContain("StackChanged", responseOutsideOrganization.WrittenData);
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(organizationConnectionId);
            await _connectionManager.RemoveConnectionAsync(otherOrganizationConnectionId);
            _connectionRegistry.Unregister(organizationConnectionId);
            _connectionRegistry.Unregister(otherOrganizationConnectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_UserMessage_SentToUserOnly()
    {
        // Arrange
        const string userId = "user-target";
        const string otherUserId = "user-other";
        using var responseTarget = new FakeHttpResponse();
        using var responseOther = new FakeHttpResponse();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        string targetConn = "conn-target-user";
        string otherConn = "conn-other-user";

        _connectionManager.AddConnection(targetConn, responseTarget, cts1.Token);
        _connectionManager.AddConnection(otherConn, responseOther, cts2.Token);
        Assert.True(_connectionRegistry.TryRegister(targetConn, userId, "target-token", []));
        Assert.True(_connectionRegistry.TryRegister(otherConn, otherUserId, "other-token", []));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = userId,
                Type = nameof(User),
                ChangeType = ChangeType.Saved
            };

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            _connectionManager.SendMessage(otherConn, new { type = "DeliveryMarker" });
            await responseTarget.WaitForFlushesAsync(1, TestCancellationToken);
            await responseOther.WaitForFlushesAsync(1, TestCancellationToken);

            // Assert
            Assert.True(responseTarget.WrittenData.Length > 0, "Target user should receive message");
            Assert.Contains("DeliveryMarker", responseOther.WrittenData);
            Assert.DoesNotContain("UserChanged", responseOther.WrittenData);
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(targetConn);
            await _connectionManager.RemoveConnectionAsync(otherConn);
            _connectionRegistry.Unregister(targetConn);
            _connectionRegistry.Unregister(otherConn);
        }
    }

    [Fact]
    public async Task OnUserMembershipChangedAsync_AddedAndRemoved_UpdatesForwardAndReverseMappings()
    {
        // Arrange
        const string userId = "membership-user";
        const string organizationId = "membership-org";
        using var response1 = new FakeHttpResponse();
        using var response2 = new FakeHttpResponse();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        string connectionId1 = "membership-conn-1";
        string connectionId2 = "membership-conn-2";

        _connectionManager.AddConnection(connectionId1, response1, cts1.Token);
        _connectionManager.AddConnection(connectionId2, response2, cts2.Token);
        Assert.True(_connectionRegistry.TryRegister(connectionId1, userId, "membership-token", []));
        Assert.True(_connectionRegistry.TryRegister(connectionId2, userId, "membership-token", []));

        try
        {
            var addMessage = new UserMembershipChanged {
                UserId = userId,
                OrganizationId = organizationId,
                ChangeType = ChangeType.Added
            };

            // Act
            await _broker.OnUserMembershipChangedAsync(addMessage, TestContext.Current.CancellationToken);

            // Assert
            var organizationConnections = _connectionRegistry.GetGroupConnections(organizationId);
            Assert.Contains(connectionId1, organizationConnections);
            Assert.Contains(connectionId2, organizationConnections);
            Assert.Contains(organizationId, _connectionRegistry.GetGroups(connectionId1));
            Assert.Contains(organizationId, _connectionRegistry.GetGroups(connectionId2));

            var removeMessage = addMessage with { ChangeType = ChangeType.Removed };
            await _broker.OnUserMembershipChangedAsync(removeMessage, TestContext.Current.CancellationToken);

            Assert.Empty(_connectionRegistry.GetGroupConnections(organizationId));
            Assert.Empty(_connectionRegistry.GetGroups(connectionId1));
            Assert.Empty(_connectionRegistry.GetGroups(connectionId2));
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(connectionId1);
            await _connectionManager.RemoveConnectionAsync(connectionId2);
            _connectionRegistry.Unregister(connectionId1);
            _connectionRegistry.Unregister(connectionId2);
        }
    }

    [Fact]
    public async Task OnUserMembershipChangedAsync_Removed_SendsRefreshToRemovedUserAndRemainingOrganizationMembers()
    {
        // Arrange
        const string removedUserId = "removed-user";
        const string remainingUserId = "remaining-user";
        const string organizationId = "shared-org";
        using var removedResponse = new FakeHttpResponse();
        using var remainingResponse = new FakeHttpResponse();
        using var removedCts = new CancellationTokenSource();
        using var remainingCts = new CancellationTokenSource();

        string removedConnectionId = "removed-conn";
        string remainingConnectionId = "remaining-conn";

        _connectionManager.AddConnection(removedConnectionId, removedResponse, removedCts.Token);
        _connectionManager.AddConnection(remainingConnectionId, remainingResponse, remainingCts.Token);
        Assert.True(_connectionRegistry.TryRegister(removedConnectionId, removedUserId, "removed-token", [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(remainingConnectionId, remainingUserId, "remaining-token", [organizationId]));

        try
        {
            var message = new UserMembershipChanged {
                UserId = removedUserId,
                OrganizationId = organizationId,
                ChangeType = ChangeType.Removed
            };

            // Act
            await _broker.OnUserMembershipChangedAsync(message, TestContext.Current.CancellationToken);
            await removedResponse.WaitForFlushesAsync(1, TestCancellationToken);
            await remainingResponse.WaitForFlushesAsync(1, TestCancellationToken);

            // Assert
            Assert.Contains(nameof(UserMembershipChanged), removedResponse.WrittenData);
            Assert.Contains(nameof(UserMembershipChanged), remainingResponse.WrittenData);
            Assert.DoesNotContain(removedConnectionId, _connectionRegistry.GetGroupConnections(organizationId));
            Assert.Empty(_connectionRegistry.GetGroups(removedConnectionId));
        }
        finally
        {
            await _connectionManager.RemoveConnectionAsync(removedConnectionId);
            await _connectionManager.RemoveConnectionAsync(remainingConnectionId);
            _connectionRegistry.Unregister(removedConnectionId);
            _connectionRegistry.Unregister(remainingConnectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_ClearsAllLocalOrganizationRegistrations()
    {
        // Arrange
        const string userId = "tracked-user";
        const string firstOrganizationId = "tracked-org-1";
        const string secondOrganizationId = "tracked-org-2";
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();

        string connectionId = "tracked-conn";
        _connectionManager.AddConnection(connectionId, response, cts.Token);
        Assert.True(_connectionRegistry.TryRegister(connectionId, userId, "tracked-token-id", [firstOrganizationId, secondOrganizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "tracked-token-id",
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = firstOrganizationId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Assert
            Assert.Null(_connectionManager.GetConnectionById(connectionId));
            Assert.Empty(_connectionRegistry.GetUserConnections(userId));
        }
        finally
        {
            _connectionRegistry.Unregister(connectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_NonOwnerCannotConsumeOwnerRevocation()
    {
        // Arrange
        const string userId = "replicated-user";
        const string tokenId = "replicated-token";
        const string connectionId = "owner-connection";
        using var ownerResponse = new FakeHttpResponse();
        using var ownerCancellation = new CancellationTokenSource();
        using var ownerSse = new SseConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var ownerWebSocket = new WebSocketConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var nonOwnerSse = new SseConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var nonOwnerWebSocket = new WebSocketConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        var ownerRegistry = new PushConnectionRegistry(TimeProvider);
        var nonOwnerRegistry = new PushConnectionRegistry(TimeProvider);
        var options = new AppOptions { EnablePush = true };
        var subscriber = GetService<Foundatio.Messaging.IMessageSubscriber>();
        var ownerBroker = new MessageBusBroker(ownerSse, ownerWebSocket, ownerRegistry, subscriber, options, Log.CreateLogger<MessageBusBroker>());
        var nonOwnerBroker = new MessageBusBroker(nonOwnerSse, nonOwnerWebSocket, nonOwnerRegistry, subscriber, options, Log.CreateLogger<MessageBusBroker>());

        ownerSse.AddConnection(connectionId, ownerResponse, ownerCancellation.Token);
        Assert.True(ownerRegistry.TryRegister(connectionId, userId, tokenId, ["organization"]));
        var message = new EntityChanged { Id = tokenId, Type = nameof(Token), ChangeType = ChangeType.Removed };
        message.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
        message.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

        // Act
        await nonOwnerBroker.OnEntityChangedAsync(message, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(ownerSse.GetConnectionById(connectionId));

        await ownerBroker.OnEntityChangedAsync(message, TestContext.Current.CancellationToken);
        Assert.Null(ownerSse.GetConnectionById(connectionId));
    }

    [Fact]
    public async Task RunAsync_TwoReplicasShareBusFanoutAndRevokeOnlyOwnedTokenConnection()
    {
        // Arrange
        const string organizationId = "replicated-organization";
        const string ownerConnectionId = "owner-connection";
        const string ownerTokenId = "owner-token";
        const string ownerUserId = "owner-user";
        const string nonOwnerConnectionId = "non-owner-connection";

        using var ownerResponse = new FakeHttpResponse();
        using var ownerCancellation = new CancellationTokenSource();
        using var ownerSse = new SseConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var ownerWebSocket = new WebSocketConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var nonOwnerResponse = new FakeHttpResponse();
        using var nonOwnerCancellation = new CancellationTokenSource();
        using var nonOwnerSse = new SseConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        using var nonOwnerWebSocket = new WebSocketConnectionManager(new AppOptions { EnablePush = true }, GetService<ITextSerializer>(), Log);
        var ownerRegistry = new PushConnectionRegistry(TimeProvider);
        var nonOwnerRegistry = new PushConnectionRegistry(TimeProvider);
        var options = new AppOptions { EnablePush = true };
        var messageBus = GetService<IMessageBus>();
        var ownerBroker = new MessageBusBroker(ownerSse, ownerWebSocket, ownerRegistry, messageBus, options, Log.CreateLogger<MessageBusBroker>());
        var nonOwnerBroker = new MessageBusBroker(nonOwnerSse, nonOwnerWebSocket, nonOwnerRegistry, messageBus, options, Log.CreateLogger<MessageBusBroker>());

        await ownerBroker.RunAsync(TestContext.Current.CancellationToken);
        await nonOwnerBroker.RunAsync(TestContext.Current.CancellationToken);

        ownerSse.AddConnection(ownerConnectionId, ownerResponse, ownerCancellation.Token);
        Assert.True(ownerRegistry.TryRegister(ownerConnectionId, ownerUserId, ownerTokenId, [organizationId]));
        nonOwnerSse.AddConnection(nonOwnerConnectionId, nonOwnerResponse, nonOwnerCancellation.Token);
        Assert.True(nonOwnerRegistry.TryRegister(nonOwnerConnectionId, "non-owner-user", "non-owner-token", [organizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "stack-1",
                Type = "Stack",
                ChangeType = ChangeType.Saved
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;

            // Act
            await messageBus.PublishAsync(entityChanged, cancellationToken: TestContext.Current.CancellationToken);
            await ownerResponse.WaitForFlushesAsync(1, TestCancellationToken);
            await nonOwnerResponse.WaitForFlushesAsync(1, TestCancellationToken);

            // Assert
            Assert.Contains("StackChanged", ownerResponse.WrittenData);
            Assert.Contains("StackChanged", nonOwnerResponse.WrittenData);

            var tokenRemoved = new EntityChanged
            {
                Id = ownerTokenId,
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            tokenRemoved.Data[ExtendedEntityChanged.KnownKeys.UserId] = ownerUserId;
            tokenRemoved.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

            await messageBus.PublishAsync(tokenRemoved, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Null(ownerSse.GetConnectionById(ownerConnectionId));
            Assert.NotNull(nonOwnerSse.GetConnectionById(nonOwnerConnectionId));
            Assert.Empty(ownerRegistry.GetUserConnections(ownerUserId));
        }
        finally
        {
            await ownerSse.RemoveConnectionAsync(ownerConnectionId);
            await nonOwnerSse.RemoveConnectionAsync(nonOwnerConnectionId);
            ownerRegistry.Unregister(ownerConnectionId);
            nonOwnerRegistry.Unregister(nonOwnerConnectionId);
        }
    }

}

/// <summary>
/// Tests for the deduplication behavior of SseConnection.
/// Validates that identical messages queued in quick succession are coalesced.
/// </summary>
public sealed class SseDeduplicationTests : TestWithServices
{
    public SseDeduplicationTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TryWrite_BlockedDrain_PreservesCriticalOrClosesWithinGracePeriod(bool releaseResponse)
    {
        // Arrange
        using var body = new GatedResponseStream();
        var context = new DefaultHttpContext();
        context.Response.Body = body;
        await using var connection = new SseConnection("blocked-drain", context.Response, GetService<ITextSerializer>(), TestContext.Current.CancellationToken, Log.CreateLogger<SseConnection>(), capacity: 1);
        Assert.True(connection.TryWrite(new { type = "SystemNotification", message = "in-flight-critical" }, canDrop: false));
        await body.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(connection.TryWrite(new { type = "StackChanged", id = "lost-invalidation" }));

        // Act
        bool retained = connection.TryWrite(new { type = "SystemNotification", message = "retained-critical" }, canDrop: false);

        // Assert
        Assert.True(retained);
        Assert.False(connection.ConnectionAborted.IsCancellationRequested);
        var lateWrites = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => connection.TryWrite(new { type = "StackChanged", id = $"late-{index}" }), TestContext.Current.CancellationToken)));
        Assert.All(lateWrites, Assert.True);
        if (releaseResponse)
            body.Release();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.Infinite, connection.ConnectionAborted).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        if (releaseResponse)
        {
            string output = System.Text.Encoding.UTF8.GetString(body.ToArray());
            Assert.Contains("in-flight-critical", output);
            Assert.Contains("retained-critical", output);
            Assert.DoesNotContain("lost-invalidation", output);
            Assert.DoesNotContain("late-", output);
        }
        Assert.Equal(9, connection.DroppedMessages);
    }

    private sealed class GatedResponseStream : MemoryStream
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _release.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteStarted.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task TryWrite_CriticalEventEvictsInvalidation_DeliversCriticalThenReconnects()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        await using var connection = new SseConnection("backpressure", response, GetService<ITextSerializer>(), TestContext.Current.CancellationToken, Log.CreateLogger<SseConnection>(), capacity: 2, startImmediately: false);
        Assert.True(connection.TryWrite(new { type = "StackChanged", id = "invalidated-stack" }));
        Assert.True(connection.TryWrite(new { type = "SystemNotification", message = "first-critical" }, canDrop: false));

        // Act
        bool replacement = connection.TryWrite(new { type = "SystemNotification", message = "replacement-critical" }, canDrop: false);
        bool lateInvalidation = connection.TryWrite(new { type = "StackChanged", id = "late-invalidation" });
        connection.Start();

        // Assert
        Assert.True(replacement);
        Assert.True(lateInvalidation);
        Assert.Contains("first-critical", response.WrittenData);
        Assert.Contains("replacement-critical", response.WrittenData);
        Assert.DoesNotContain("invalidated-stack", response.WrittenData);
        Assert.DoesNotContain("late-invalidation", response.WrittenData);
        Assert.True(connection.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(2, connection.DroppedMessages);
    }

    [Fact]
    public async Task TryWrite_CriticalEventsDuringDrain_ReplaceRemainingInvalidationsBeforeReconnect()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        await using var connection = new SseConnection("multiple-critical", response, GetService<ITextSerializer>(), TestContext.Current.CancellationToken, Log.CreateLogger<SseConnection>(), capacity: 2, startImmediately: false);
        Assert.True(connection.TryWrite(new { type = "StackChanged", id = "first-invalidation" }));
        Assert.True(connection.TryWrite(new { type = "StackChanged", id = "second-invalidation" }));

        // Act
        bool firstCritical = connection.TryWrite(new { type = "SystemNotification", message = "first-critical" }, canDrop: false);
        bool secondCritical = connection.TryWrite(new { type = "SystemNotification", message = "second-critical" }, canDrop: false);
        bool overflowCritical = connection.TryWrite(new { type = "SystemNotification", message = "overflow-critical" }, canDrop: false);
        connection.Start();

        // Assert
        Assert.True(firstCritical);
        Assert.True(secondCritical);
        Assert.True(overflowCritical);
        Assert.Contains("first-critical", response.WrittenData);
        Assert.Contains("second-critical", response.WrittenData);
        Assert.DoesNotContain("overflow-critical", response.WrittenData);
        Assert.DoesNotContain("invalidation", response.WrittenData);
        Assert.True(connection.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(3, connection.DroppedMessages);
    }

    [Fact]
    public async Task TryEnqueue_CompletedDrain_RejectsCriticalProducerAfterDisposal()
    {
        // Arrange
        var queue = new SseConnection.DedupQueue(1);
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "invalidation", CanDrop = true });
        Assert.Equal(SseConnection.EnqueueResult.ReplacedDroppable, queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical" }));
        await queue.DequeueAsync(TestContext.Current.CancellationToken);

        // Act
        queue.Complete();
        queue.Dispose();

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.Closed, queue.TryEnqueue(new SseConnection.SseEvent { Data = "late-critical" }));
    }

    [Fact]
    public async Task TryWrite_FullQueue_DeduplicatesOrAbortsOnNewInvalidation()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        await using var connection = new SseConnection("full-queue", response, GetService<ITextSerializer>(), TestContext.Current.CancellationToken, Log.CreateLogger<SseConnection>(), capacity: 1, startImmediately: false);
        var message = new { type = "StackChanged", id = "stack" };
        Assert.True(connection.TryWrite(message));

        // Act
        bool duplicate = connection.TryWrite(message);

        // Assert
        Assert.True(duplicate);
        Assert.False(connection.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(1, connection.DedupedMessages);
        Assert.Equal(0, connection.DroppedMessages);

        Assert.False(connection.TryWrite(new { type = "StackChanged", id = "other" }));
        Assert.True(connection.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(1, connection.DroppedMessages);
    }

    [Fact]
    public async Task TryWrite_CriticalEventEvictsKeepAlive_DoesNotRequireReconnect()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        await using var connection = new SseConnection("keepalive-backpressure", response, GetService<ITextSerializer>(), TestContext.Current.CancellationToken, Log.CreateLogger<SseConnection>(), capacity: 1, startImmediately: false);
        Assert.True(connection.TryWriteKeepAlive());

        // Act
        bool critical = connection.TryWrite(new { type = "SystemNotification", message = "critical" }, canDrop: false);
        connection.Start();

        // Assert
        Assert.True(critical);
        Assert.Contains("critical", response.WrittenData);
        Assert.False(connection.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(0, connection.DroppedMessages);
    }

    [Fact]
    public async Task DuplicateMessages_AreDeduped_OnlyOneQueued()
    {
        // Arrange
        var queue = new SseConnection.DedupQueue(8);
        var evt = new SseConnection.SseEvent { Data = "{\"type\":\"StackChanged\",\"id\":\"stack-123\",\"change_type\":1}", DedupeKey = "stack-123" };
        int dedupedCount = 0;

        // Act
        for (int i = 0; i < 5; i++)
        {
            if (queue.TryEnqueue(evt) == SseConnection.EnqueueResult.Deduped)
                dedupedCount++;
        }

        using var cts = new CancellationTokenSource();
        var queued = await queue.DequeueAsync(cts.Token);

        // Assert
        Assert.NotNull(queued);
        Assert.Equal(evt.Data, queued!.Value.Data);
        Assert.Equal(4, dedupedCount);
    }

    [Fact]
    public async Task DifferentMessages_AreNotDeduped()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();
        var serializer = GetService<ITextSerializer>();

        await using var connection = new SseConnection("dedup-test-2", response, serializer, cts.Token, Log.CreateLogger<SseConnection>());

        // Act
        connection.TryWrite(new { type = "StackChanged", id = "stack-1" });
        connection.TryWrite(new { type = "StackChanged", id = "stack-2" });
        connection.TryWrite(new { type = "ProjectChanged", id = "proj-1" });

        await response.WaitForFlushesAsync(3, TestCancellationToken);

        // Assert
        string output = response.WrittenData;
        int dataLineCount = output.Split("data: ").Length - 1;
        Assert.Equal(3, dataLineCount);
        Assert.Equal(0, connection.DedupedMessages);
    }

    [Fact]
    public async Task SameMessage_AfterFirstIsConsumed_IsNotDeduped()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();
        var serializer = GetService<ITextSerializer>();

        await using var connection = new SseConnection("dedup-test-3", response, serializer, cts.Token, Log.CreateLogger<SseConnection>());

        var message = new { type = "StackChanged", id = "stack-repeat" };

        // Act
        connection.TryWrite(message);
        await response.WaitForFlushesAsync(1, TestCancellationToken);

        // Send same message again — should NOT be deduped because first was already consumed
        connection.TryWrite(message);
        await response.WaitForFlushesAsync(1, TestCancellationToken);

        // Assert
        string output = response.WrittenData;
        int dataLineCount = output.Split("data: ").Length - 1;
        Assert.Equal(2, dataLineCount);
        Assert.Equal(0, connection.DedupedMessages);
    }

    [Fact]
    public async Task KeepAlive_IsNeverDeduped()
    {
        // Arrange
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();
        var serializer = GetService<ITextSerializer>();

        await using var connection = new SseConnection("dedup-test-4", response, serializer, cts.Token, Log.CreateLogger<SseConnection>());

        // Act
        connection.TryWriteKeepAlive();
        connection.TryWriteKeepAlive();
        connection.TryWriteKeepAlive();

        await response.WaitForFlushesAsync(3, TestCancellationToken);

        // Assert
        string output = response.WrittenData;
        int keepAliveCount = output.Split(": keepalive").Length - 1;
        Assert.Equal(3, keepAliveCount);
    }

    [Fact]
    public async Task TryEnqueue_CapacityExceeded_RejectsOverflowWithoutPhantomSignal()
    {
        // Arrange
        using var queue = new SseConnection.DedupQueue(3);

        // Act
        for (int i = 0; i < 3; i++)
            queue.TryEnqueue(new SseConnection.SseEvent { Data = $"msg-{i}", DedupeKey = $"key-{i}" });
        var overflow = queue.TryEnqueue(new SseConnection.SseEvent { Data = "overflow", DedupeKey = "overflow" });

        var item1 = await queue.DequeueAsync(TestContext.Current.CancellationToken);
        var item2 = await queue.DequeueAsync(TestContext.Current.CancellationToken);
        var item3 = await queue.DequeueAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.Full, overflow);
        Assert.Equal("msg-0", item1!.Value.Data);
        Assert.Equal("msg-1", item2!.Value.Data);
        Assert.Equal("msg-2", item3!.Value.Data);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = queue.DequeueAsync(cts.Token);
        Assert.False(pending.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }

    [Fact]
    public async Task CriticalMessage_WhenQueueContainsDroppableMessage_ReplacesDroppableMessage()
    {
        // Arrange
        var queue = new SseConnection.DedupQueue(2);
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "lossy-1", DedupeKey = "lossy-1", CanDrop = true });
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-1" });

        // Act
        var result = queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-2" });

        using var cts = new CancellationTokenSource();
        var item1 = await queue.DequeueAsync(cts.Token);
        var item2 = await queue.DequeueAsync(cts.Token);

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.ReplacedDroppable, result);
        Assert.Equal("critical-1", item1!.Value.Data);
        Assert.Equal("critical-2", item2!.Value.Data);
        Assert.Equal(SseConnection.EnqueueResult.Draining, queue.TryEnqueue(new SseConnection.SseEvent { Data = "late", CanDrop = true }));
        Assert.Null(await queue.DequeueAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DroppableMessage_WhenQueueFullOfCriticalMessages_DoesNotEvictCriticalMessage()
    {
        // Arrange
        using var queue = new SseConnection.DedupQueue(1);
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-1" });

        // Act
        var result = queue.TryEnqueue(new SseConnection.SseEvent { Data = "lossy-1", DedupeKey = "lossy-1", CanDrop = true });
        var item = await queue.DequeueAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.Full, result);
        Assert.True(item.HasValue);
        Assert.Equal("critical-1", item.GetValueOrDefault().Data);
    }

    [Fact]
    public async Task CriticalMessage_WhenQueueFullOfCriticalMessages_ReturnsFullWithoutEviction()
    {
        // Arrange
        using var queue = new SseConnection.DedupQueue(1);
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-1" });

        // Act
        var result = queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-2" });
        var item = await queue.DequeueAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.Full, result);
        Assert.Equal("critical-1", item!.Value.Data);
    }

    [Fact]
    public async Task KeepAlive_WhenQueueFull_DoesNotEvictCriticalMessage()
    {
        // Arrange
        var queue = new SseConnection.DedupQueue(1);
        queue.TryEnqueue(new SseConnection.SseEvent { Data = "critical-1" });

        // Act
        var result = queue.TryEnqueue(SseConnection.SseEvent.KeepAlive);

        using var cts = new CancellationTokenSource();
        var item = await queue.DequeueAsync(cts.Token);

        // Assert
        Assert.Equal(SseConnection.EnqueueResult.Full, result);
        Assert.True(item.HasValue);
        var dequeued = item.GetValueOrDefault();
        Assert.Equal("critical-1", dequeued.Data);
        Assert.False(dequeued.IsKeepAlive);
    }
}
