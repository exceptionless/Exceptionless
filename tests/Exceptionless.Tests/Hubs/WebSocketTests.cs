using System.Net.WebSockets;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Utility;
using Exceptionless.Web.Hubs;
using Foundatio.Repositories.Models;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Exceptionless.Tests.Hubs;

/// <summary>
/// Tests for <see cref="MessageBusBroker"/> WebSocket behavior.  Calls
/// <see cref="MessageBusBroker.OnEntityChangedAsync"/> directly so they do not depend on
/// message bus wiring or <c>EnableWebSockets</c> in test host configuration.
/// </summary>
public sealed class WebSocketTests : TestWithServices
{
    private readonly MessageBusBroker _broker;
    private readonly IConnectionMapping _connectionMapping;
    private readonly WebSocketConnectionManager _connectionManager;

    public WebSocketTests(ITestOutputHelper output) : base(output)
    {
        _broker = GetService<MessageBusBroker>();
        _connectionMapping = GetService<IConnectionMapping>();
        _connectionManager = GetService<WebSocketConnectionManager>();
    }

    [Fact]
    public async Task Invoke_UnauthenticatedPushRequest_ClosesWithExplicitUnauthorizedStatus()
    {
        var socket = new TestWebSocket();
        var feature = new TestWebSocketFeature(socket);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v2/push";
        context.Features.Set<IHttpWebSocketFeature>(feature);
        bool calledNext = false;
        var middleware = new MessageBusBrokerMiddleware(
            _ =>
            {
                calledNext = true;
                return Task.CompletedTask;
            },
            _connectionManager,
            _connectionMapping,
            GetService<ILogger<MessageBusBrokerMiddleware>>());

        await middleware.Invoke(context);

        Assert.False(calledNext);
        Assert.True(feature.WasAccepted);
        Assert.Equal(0, socket.CloseCount);
        Assert.Equal(1, socket.CloseOutputCount);
        Assert.Equal((WebSocketCloseStatus)4401, socket.RequestedCloseStatus);
        Assert.Equal("Unauthorized", socket.RequestedCloseStatusDescription);
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_ClosesAndUnregistersOnlyLocalWebSockets()
    {
        // Arrange
        const string userId = "test-user-id";
        const string organizationId = "test-organization-id";
        const string remoteConnectionId = "remote-replica-connection";
        var socket1 = new TestWebSocket();
        var socket2 = new TestWebSocket();
        var unrelatedSocket = new TestWebSocket();

        string connectionId1 = _connectionManager.AddWebSocket(socket1);
        string connectionId2 = _connectionManager.AddWebSocket(socket2);
        string unrelatedConnectionId = _connectionManager.AddWebSocket(unrelatedSocket);

        try
        {
            await _connectionMapping.UserIdAddAsync(userId, remoteConnectionId);
            await _connectionMapping.GroupAddAsync(organizationId, remoteConnectionId);
            await _connectionMapping.UserIdAddAsync(userId, connectionId1);
            await _connectionMapping.UserIdAddAsync(userId, connectionId2);
            await _connectionMapping.GroupAddAsync(organizationId, connectionId1);
            await _connectionMapping.GroupAddAsync(organizationId, connectionId2);
            await _connectionMapping.GroupAddAsync(organizationId, unrelatedConnectionId);

            var entityChanged = new EntityChanged
            {
                Id = "test-token-id",
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

            // Act — call the broker directly; no message bus or EnableWebSockets dependency
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Assert – sockets closed and removed from manager
            Assert.Null(_connectionManager.GetWebSocketById(connectionId1));
            Assert.Null(_connectionManager.GetWebSocketById(connectionId2));
            Assert.Same(unrelatedSocket, _connectionManager.GetWebSocketById(unrelatedConnectionId));

            Assert.Equal(1, socket1.CloseCount);
            Assert.Equal(1, socket2.CloseCount);
            Assert.Equal(0, unrelatedSocket.CloseCount);

            // The other replica still needs its user and group registrations.
            var remaining = await _connectionMapping.GetUserIdConnectionsAsync(userId);
            Assert.Equal(remoteConnectionId, Assert.Single(remaining));
            var organizationConnections = await _connectionMapping.GetGroupConnectionsAsync(organizationId);
            Assert.Contains(remoteConnectionId, organizationConnections);
            Assert.DoesNotContain(connectionId1, organizationConnections);
            Assert.DoesNotContain(connectionId2, organizationConnections);
            Assert.Contains(unrelatedConnectionId, organizationConnections);
        }
        finally
        {
            await _connectionMapping.UserIdRemoveAsync(userId, remoteConnectionId);
            await _connectionMapping.GroupRemoveAsync(organizationId, remoteConnectionId);
            await _connectionMapping.GroupRemoveAsync(organizationId, unrelatedConnectionId);
            await _connectionManager.RemoveWebSocketAsync(unrelatedConnectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_PeersNeverAnswerClose_ClosesAllAtOnceAndAborts()
    {
        // Arrange
        const string userId = "test-user-id-silent";
        TestWebSocket[] sockets = [new() { AnswersClose = false }, new() { AnswersClose = false }];
        foreach (var socket in sockets)
            await _connectionMapping.UserIdAddAsync(userId, _connectionManager.AddWebSocket(socket));

        var entityChanged = new EntityChanged { Id = "test-token-id", Type = nameof(Token), ChangeType = ChangeType.Removed };
        entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
        entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

        // Act
        var handled = _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);
        int closing = sockets.Count(s => s.CloseCount == 1);
        await handled.WaitAsync(TimeSpan.FromSeconds(30), TestCancellationToken);

        // Assert
        Assert.Equal(2, closing);
        Assert.All(sockets, s => Assert.Equal(WebSocketState.Aborted, s.State));
    }

    [Fact]
    public async Task OnEntityChangedAsync_NonAuthTokenRemoved_DoesNotCloseWebSockets()
    {
        // Arrange
        const string userId = "test-user-id-2";
        var socket = new TestWebSocket();
        string connectionId = _connectionManager.AddWebSocket(socket);

        try
        {
            await _connectionMapping.UserIdAddAsync(userId, connectionId);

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

            // Assert – socket should NOT be closed for a non-auth token removal
            Assert.Equal(0, socket.CloseCount);
            Assert.Same(socket, _connectionManager.GetWebSocketById(connectionId));
        }
        finally
        {
            await _connectionMapping.UserIdRemoveAsync(userId, connectionId);
            await _connectionManager.RemoveWebSocketAsync(connectionId);
        }
    }

    [Theory]
    [InlineData(ChangeType.Added)]
    [InlineData(ChangeType.Removed)]
    public async Task OnUserMembershipChangedAsync_MembershipChanged_NotifiesMemberAndChangedUser(ChangeType changeType)
    {
        // Arrange
        const string userId = "membership-user-id";
        const string organizationId = "membership-organization-id";
        var userSocket = new TestWebSocket();
        var memberSocket = new TestWebSocket();
        string userConnectionId = _connectionManager.AddWebSocket(userSocket);
        string memberConnectionId = _connectionManager.AddWebSocket(memberSocket);

        try
        {
            await _connectionMapping.UserIdAddAsync(userId, userConnectionId);
            await _connectionMapping.GroupAddAsync(organizationId, memberConnectionId);
            if (changeType is ChangeType.Removed)
                await _connectionMapping.GroupAddAsync(organizationId, userConnectionId);

            var message = new UserMembershipChanged { ChangeType = changeType, UserId = userId, OrganizationId = organizationId };

            // Act
            await _broker.OnUserMembershipChangedAsync(message, TestCancellationToken);

            // Assert
            await WaitForMessageAsync(memberSocket);
            await WaitForMessageAsync(userSocket);
            // Sends run on the thread pool; give a duplicate (group send plus direct send) time to arrive before counting.
            await Task.Delay(TimeSpan.FromMilliseconds(250), TestCancellationToken);
            Assert.Single(memberSocket.SentMessages);
            Assert.Single(userSocket.SentMessages);
            Assert.Contains("\"UserMembershipChanged\"", userSocket.SentMessages[0]);
            Assert.Contains(organizationId, userSocket.SentMessages[0]);
        }
        finally
        {
            await _connectionMapping.GroupRemoveAsync(organizationId, memberConnectionId);
            await _connectionMapping.GroupRemoveAsync(organizationId, userConnectionId);
            await _connectionMapping.UserIdRemoveAsync(userId, userConnectionId);
            await _connectionManager.RemoveWebSocketAsync(memberConnectionId);
            await _connectionManager.RemoveWebSocketAsync(userConnectionId);
        }
    }

    [Fact]
    public async Task OnUserMembershipChangedAsync_ConnectionOnAnotherReplica_LeavesRegistrationToThatReplica()
    {
        // Arrange
        const string userId = "replica-user-id";
        const string organizationId = "replica-organization-id";
        const string remoteConnectionId = "remote-replica-connection";
        string localConnectionId = _connectionManager.AddWebSocket(new TestWebSocket());

        try
        {
            await _connectionMapping.UserIdAddAsync(userId, localConnectionId);
            await _connectionMapping.UserIdAddAsync(userId, remoteConnectionId);

            var message = new UserMembershipChanged { ChangeType = ChangeType.Added, UserId = userId, OrganizationId = organizationId };

            // Act
            await _broker.OnUserMembershipChangedAsync(message, TestCancellationToken);

            // Assert
            var organizationConnections = await _connectionMapping.GetGroupConnectionsAsync(organizationId);
            Assert.Equal(localConnectionId, Assert.Single(organizationConnections));
        }
        finally
        {
            await _connectionMapping.GroupRemoveAsync(organizationId, localConnectionId);
            await _connectionMapping.UserIdRemoveAsync(userId, localConnectionId);
            await _connectionMapping.UserIdRemoveAsync(userId, remoteConnectionId);
            await _connectionManager.RemoveWebSocketAsync(localConnectionId);
        }
    }

    private async Task WaitForMessageAsync(TestWebSocket socket)
    {
        // Sends are queued on the thread pool, so wait for the observable result instead of sleeping a fixed time.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (socket.SentMessages.Count == 0)
            await Task.Delay(10, timeout.Token);
    }

    private sealed class TestWebSocketFeature(WebSocket socket) : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest => true;
        public bool WasAccepted { get; private set; }

        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            WasAccepted = true;
            return Task.FromResult(socket);
        }
    }
}
