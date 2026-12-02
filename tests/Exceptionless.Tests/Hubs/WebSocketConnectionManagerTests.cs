using System.Net.WebSockets;
using Exceptionless.Core;
using Exceptionless.Web.Hubs;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class WebSocketConnectionManagerTests : TestWithServices
{
    public WebSocketConnectionManagerTests(ITestOutputHelper output) : base(output) { }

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
        Assert.Equal(connectionId, manager.GetConnectionId(socket));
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
    public async Task RemoveConnectionAsync_ClosedSocket_RemovesWithoutClosingAgain()
    {
        // Arrange
        using var manager = CreateManager();
        var socket = new TestWebSocket(WebSocketState.Closed);
        string connectionId = manager.AddConnection(socket);

        // Act
        await manager.RemoveConnectionAsync(connectionId);

        // Assert
        Assert.Null(manager.GetConnectionById(connectionId));
        Assert.Empty(manager.GetAll());
        Assert.Equal(0, socket.CloseCount);
    }

    [Fact]
    public async Task RemoveConnectionAsync_UnknownConnection_DoesNothing()
    {
        // Arrange
        using var manager = CreateManager();

        // Act
        await manager.RemoveConnectionAsync("missing");

        // Assert
        Assert.Empty(manager.GetAll());
    }

    [Fact]
    public void SendMessageToAll_ClosedSockets_DoesNotSend()
    {
        // Arrange
        using var manager = CreateManager();
        var socket = new TestWebSocket(WebSocketState.Closed);
        manager.AddConnection(socket);

        // Act
        manager.SendMessageToAll(new { type = "test" });

        // Assert
        Assert.Empty(socket.SentMessages);
    }

    [Fact]
    public void SendMessageToAll_SerializationFailure_PropagatesException()
    {
        // Arrange
        using var manager = CreateManager();
        manager.AddConnection(new TestWebSocket());
        var message = new CyclicMessage();
        message.Self = message;

        // Act
        var exception = Record.Exception(() => manager.SendMessageToAll(message));

        // Assert
        Assert.NotNull(exception);
    }

    private WebSocketConnectionManager CreateManager()
    {
        var options = new AppOptions { EnablePush = false };
        return new WebSocketConnectionManager(options, GetService<ITextSerializer>(), Log);
    }

    private sealed class CyclicMessage
    {
        public CyclicMessage? Self { get; set; }
    }
}
