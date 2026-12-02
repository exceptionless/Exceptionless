using System.Net.WebSockets;
using Exceptionless.Core;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Web.Hubs;
using Foundatio.Repositories.Models;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class WebSocketConnectionCompatibilityTests : TestWithServices
{
    public WebSocketConnectionCompatibilityTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void AddConnection_NewSocket_CanLookupAndEnumerateConnection()
    {
        // Arrange
        using var manager = CreateManager();
        var socket = new TestWebSocket();

        // Act
        string connectionId = manager.AddConnection(socket);

        // Assert
        Assert.False(String.IsNullOrEmpty(connectionId));
        Assert.Same(socket, manager.GetConnectionById(connectionId));
        Assert.Same(socket, Assert.Single(manager.GetAll()));
    }

    [Fact]
    public async Task RemoveConnectionAsync_ExistingConnection_RemovesAndClosesSocket()
    {
        // Arrange
        using var manager = CreateManager();
        var socket = new TestWebSocket();
        string connectionId = manager.AddConnection(socket);

        // Act
        await manager.RemoveConnectionAsync(connectionId);

        // Assert
        Assert.Null(manager.GetConnectionById(connectionId));
        Assert.Empty(manager.GetAll());
        Assert.Equal(1, socket.CloseCount);
        Assert.Equal(WebSocketState.Closed, socket.State);
    }

    [Fact]
    public void SendMessage_ClosedSocket_ReturnsFalseAndRemovesConnection()
    {
        // Arrange
        using var manager = CreateManager();
        var socket = new TestWebSocket(WebSocketState.Closed);
        string connectionId = manager.AddConnection(socket);

        // Act
        bool sent = manager.SendMessage(connectionId, new { type = "test" });

        // Assert
        Assert.False(sent);
        Assert.Null(manager.GetConnectionById(connectionId));
    }

    private WebSocketConnectionManager CreateManager()
    {
        var options = new AppOptions { EnablePush = true };
        return new WebSocketConnectionManager(options, GetService<ITextSerializer>(), Log);
    }
}

public sealed class PushCompatibilityBrokerTests : TestWithServices
{
    private readonly MessageBusBroker _broker;
    private readonly SseConnectionManager _sseConnectionManager;
    private readonly WebSocketConnectionManager _webSocketConnectionManager;
    private readonly PushConnectionRegistry _connectionRegistry;

    public PushCompatibilityBrokerTests(ITestOutputHelper output) : base(output)
    {
        _broker = GetService<MessageBusBroker>();
        _sseConnectionManager = GetService<SseConnectionManager>();
        _webSocketConnectionManager = GetService<WebSocketConnectionManager>();
        _connectionRegistry = GetService<PushConnectionRegistry>();
    }

    [Fact]
    public async Task OnEntityChangedAsync_FansOutToSseAndWebSocketConnections()
    {
        // Arrange
        const string organizationId = "compat-org";
        using var response = new FakeHttpResponse();
        using var cts = new CancellationTokenSource();
        var socket = new TestWebSocket();

        string sseConnectionId = "compat-sse";
        string webSocketConnectionId = _webSocketConnectionManager.AddConnection(socket);
        _sseConnectionManager.AddConnection(sseConnectionId, response, cts.Token);
        Assert.True(_connectionRegistry.TryRegister(sseConnectionId, "sse-user", "sse-token", [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(webSocketConnectionId, "websocket-user", "websocket-token", [organizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "stack-compat",
                Type = "Stack",
                ChangeType = ChangeType.Saved
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);
            await response.WaitForFlushesAsync(1, TestCancellationToken);

            // Assert
            Assert.Contains("StackChanged", response.WrittenData);
            Assert.Single(socket.SentMessages);
            Assert.Contains("StackChanged", socket.SentMessages[0]);
        }
        finally
        {
            await _sseConnectionManager.RemoveConnectionAsync(sseConnectionId);
            await _webSocketConnectionManager.RemoveConnectionAsync(webSocketConnectionId);
            _connectionRegistry.Unregister(sseConnectionId);
            _connectionRegistry.Unregister(webSocketConnectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_AuthTokenRemoved_ClosesWebSocketConnectionsAndClearsLocalRegistration()
    {
        // Arrange
        const string userId = "compat-user";
        const string organizationId = "compat-org";
        var socket = new TestWebSocket();
        string connectionId = _webSocketConnectionManager.AddConnection(socket);
        Assert.True(_connectionRegistry.TryRegister(connectionId, userId, "compat-token", [organizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = "compat-token",
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.UserId] = userId;
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.IsAuthenticationToken] = true;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Assert
            Assert.Null(_webSocketConnectionManager.GetConnectionById(connectionId));
            Assert.Equal(1, socket.CloseCount);
            Assert.Empty(_connectionRegistry.GetUserConnections(userId));
        }
        finally
        {
            _connectionRegistry.Unregister(connectionId);
        }
    }

    [Fact]
    public async Task OnEntityChangedAsync_ProjectTokenRemoved_ClosesOrganizationOnlyConnection()
    {
        // Arrange
        const string organizationId = "project-token-organization";
        const string removedTokenId = "removed-project-token";
        var removedSocket = new TestWebSocket();
        var activeSocket = new TestWebSocket();
        string removedConnectionId = _webSocketConnectionManager.AddConnection(removedSocket);
        string activeConnectionId = _webSocketConnectionManager.AddConnection(activeSocket);
        Assert.True(_connectionRegistry.TryRegister(removedConnectionId, null, removedTokenId, [organizationId]));
        Assert.True(_connectionRegistry.TryRegister(activeConnectionId, null, "active-project-token", [organizationId]));

        try
        {
            var entityChanged = new EntityChanged
            {
                Id = removedTokenId,
                Type = nameof(Token),
                ChangeType = ChangeType.Removed
            };
            entityChanged.Data[ExtendedEntityChanged.KnownKeys.OrganizationId] = organizationId;

            // Act
            await _broker.OnEntityChangedAsync(entityChanged, CancellationToken.None);

            // Assert
            Assert.Null(_webSocketConnectionManager.GetConnectionById(removedConnectionId));
            Assert.Same(activeSocket, _webSocketConnectionManager.GetConnectionById(activeConnectionId));
            Assert.Equal(1, removedSocket.CloseCount);
            Assert.Equal(0, activeSocket.CloseCount);
            Assert.Equal([activeConnectionId], _connectionRegistry.GetGroupConnections(organizationId));
        }
        finally
        {
            await _webSocketConnectionManager.RemoveConnectionAsync(activeConnectionId);
            _connectionRegistry.Unregister(removedConnectionId);
            _connectionRegistry.Unregister(activeConnectionId);
        }
    }
}
