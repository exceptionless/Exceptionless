using System.Net.WebSockets;
using System.Text;

namespace Exceptionless.Tests.Hubs;

internal sealed class TestWebSocket : WebSocket
{
    private WebSocketState _state;

    public TestWebSocket(WebSocketState state = WebSocketState.Open)
    {
        _state = state;
    }

    public bool AnswersClose { get; init; } = true;
    public int CloseCount => _closeCount;
    private int _closeCount;
    public int CloseOutputCount => _closeOutputCount;
    private int _closeOutputCount;
    public WebSocketCloseStatus? RequestedCloseStatus { get; private set; }
    public string? RequestedCloseStatusDescription { get; private set; }
    public List<string> SentMessages { get; } = [];
    public Queue<Task<WebSocketReceiveResult>> Receives { get; init; } = [];
    public override WebSocketCloseStatus? CloseStatus { get; } = WebSocketCloseStatus.NormalClosure;
    public override string? CloseStatusDescription { get; } = "Closed";
    public override string? SubProtocol { get; } = null;
    public override WebSocketState State => _state;

    public override void Abort()
    {
        _state = WebSocketState.Aborted;
    }

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _closeCount);
        RequestedCloseStatus = closeStatus;
        RequestedCloseStatusDescription = statusDescription;
        _state = AnswersClose ? WebSocketState.Closed : WebSocketState.CloseSent;
        return AnswersClose ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancellationToken);
    }

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _closeOutputCount);
        RequestedCloseStatus = closeStatus;
        RequestedCloseStatusDescription = statusDescription;
        _state = WebSocketState.CloseSent;
        return Task.CompletedTask;
    }

    public override void Dispose() { }

    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        return Receives.TryDequeue(out var receive) ? receive : Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Text, true));
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        SentMessages.Add(Encoding.ASCII.GetString(buffer.Array!, buffer.Offset, buffer.Count));
        return Task.CompletedTask;
    }
}
