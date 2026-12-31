using System.Net.WebSockets;
using System.Security.Claims;
using Exceptionless.Core.Extensions;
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

    [Theory]
    [InlineData(null)]
    [InlineData(WebSocketError.ConnectionClosedPrematurely)]
    // The broker's close can read the peer's reply first, which leaves the middleware reading a closed socket.
    [InlineData(WebSocketError.InvalidState)]
    public async Task Invoke_ConnectionEnds_UnregistersUserAndOrganization(WebSocketError? receiveError)
    {
        // Arrange
        const string userId = "signed-in-user-id";
        const string organizationId = "signed-in-organization-id";
        var receive = new TaskCompletionSource<WebSocketReceiveResult>();
        var text = Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Text, true));
        var socket = new TestWebSocket { Receives = new([text, text, receive.Task]) };
        var user = new User { Id = userId, FullName = "Test User", EmailAddress = "test@localhost", OrganizationIds = { organizationId } };
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(user.ToIdentity()) };
        context.Request.Path = "/api/v2/push";
        context.Features.Set<IHttpWebSocketFeature>(new TestWebSocketFeature(socket));
        var logger = GetService<ILogger<MessageBusBrokerMiddleware>>();
        var middleware = new MessageBusBrokerMiddleware(_ => Task.CompletedTask, _connectionManager, _connectionMapping, logger);

        // Act
        var request = middleware.Invoke(context);
        var openUserConnections = await _connectionMapping.GetUserIdConnectionsAsync(userId);
        var openOrganizationConnections = await _connectionMapping.GetGroupConnectionsAsync(organizationId);
        if (receiveError is { } error)
            receive.SetException(new WebSocketException(error));
        else
            receive.SetResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, null));

        var exception = await Record.ExceptionAsync(() => request);

        // Assert
        Assert.Single(openUserConnections);
        Assert.Single(openOrganizationConnections);
        Assert.Equal(receiveError is WebSocketError.InvalidState, exception is not null);
        Assert.Empty(await _connectionMapping.GetUserIdConnectionsAsync(userId));
        Assert.Empty(await _connectionMapping.GetGroupConnectionsAsync(organizationId));
        Assert.Empty(_connectionManager.GetAll());
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_ClosesLocalWebSocketsAndKeepsRemoteRegistration()
    {
        // Arrange
        const string userId = "test-user-id";
        const string remoteConnectionId = "remote-replica-connection";
        var socket1 = new TestWebSocket();
        var socket2 = new TestWebSocket();
        var unrelatedSocket = new TestWebSocket();

        string connectionId1 = _connectionManager.AddWebSocket(socket1);
        string connectionId2 = _connectionManager.AddWebSocket(socket2);
        string unrelatedConnectionId = _connectionManager.AddWebSocket(unrelatedSocket);

        await _connectionMapping.UserIdAddAsync(userId, remoteConnectionId);
        await _connectionMapping.UserIdAddAsync(userId, connectionId1);
        await _connectionMapping.UserIdAddAsync(userId, connectionId2);

        var entityChanged = new EntityChanged
        {
            Id = "test-token-id",
            Type = nameof(Token),
            ChangeType = ChangeType.Removed
        };
        entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
        entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

        // Act
        await _broker.OnEntityChangedAsync(entityChanged, TestCancellationToken);

        // Assert
        Assert.Null(_connectionManager.GetWebSocketById(connectionId1));
        Assert.Null(_connectionManager.GetWebSocketById(connectionId2));
        Assert.Same(unrelatedSocket, _connectionManager.GetWebSocketById(unrelatedConnectionId));

        Assert.Equal(1, socket1.CloseCount);
        Assert.Equal(1, socket2.CloseCount);
        Assert.Equal(0, unrelatedSocket.CloseCount);

        // The other replica still needs its registration to find and close its socket.
        Assert.Contains(remoteConnectionId, await _connectionMapping.GetUserIdConnectionsAsync(userId));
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
        var handled = _broker.OnEntityChangedAsync(entityChanged, TestCancellationToken);
        int closing = sockets.Count(s => s.CloseCount is 1);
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

    [Fact]
    public async Task OnEntityChangedAsync_UserSaved_SendsToEachOfTheUsersConnections()
    {
        // Arrange
        const string userId = "saved-user-id";
        TestWebSocket[] userSockets = [new(), new()];
        var unrelatedSocket = new TestWebSocket();
        foreach (var socket in userSockets)
            await _connectionMapping.UserIdAddAsync(userId, _connectionManager.AddWebSocket(socket));

        _connectionManager.AddWebSocket(unrelatedSocket);
        var entityChanged = new EntityChanged { Id = userId, Type = nameof(User), ChangeType = ChangeType.Saved };

        // Act
        await _broker.OnEntityChangedAsync(entityChanged, TestCancellationToken);
        foreach (var socket in userSockets)
            await WaitForMessageAsync(socket);

        // Assert
        Assert.All(userSockets, socket => Assert.Contains("\"UserChanged\"", Assert.Single(socket.SentMessages)));
        Assert.Empty(unrelatedSocket.SentMessages);
    }

    [Fact]
    public async Task TypedBroadcastAsync_SystemNotification_SendsToEveryConnection()
    {
        // Arrange
        TestWebSocket[] sockets = [new(), new()];
        foreach (var socket in sockets)
            _connectionManager.AddWebSocket(socket);

        var notification = new SystemNotification { Date = DateTime.UtcNow, Message = "Maintenance tonight" };

        // Act
        await _broker.TypedBroadcastAsync(notification);
        foreach (var socket in sockets)
            await WaitForMessageAsync(socket);

        // Assert
        Assert.All(sockets, socket =>
        {
            string message = Assert.Single(socket.SentMessages);
            Assert.Contains("\"SystemNotification\"", message);
            Assert.Contains("Maintenance tonight", message);
        });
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
        await _connectionMapping.UserIdAddAsync(userId, localConnectionId);
        await _connectionMapping.UserIdAddAsync(userId, remoteConnectionId);
        var message = new UserMembershipChanged { ChangeType = ChangeType.Added, UserId = userId, OrganizationId = organizationId };

        // Act
        await _broker.OnUserMembershipChangedAsync(message, TestCancellationToken);

        // Assert
        var organizationConnections = await _connectionMapping.GetGroupConnectionsAsync(organizationId);
        Assert.Equal(localConnectionId, Assert.Single(organizationConnections));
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

        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            return Task.FromResult(socket);
        }
    }
}
