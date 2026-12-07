using System.Net.WebSockets;
using System.Text;
using DeskNotifier.Plugins.Mattermost.Events;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Tests.Events;

public class WebSocketEventStreamTests
{
    [Fact]
    public async Task Read_ServerClosesConnection_ThrowsWebSocketException()
    {
        var socket = new ScriptedSocket(Text("""{"event":"hello"}"""), Close());
        var received = new List<string>();

        var ex = await Assert.ThrowsAsync<WebSocketException>(async () =>
        {
            await foreach (var text in WebSocketEventStream.ReadAsync(socket, CancellationToken.None))
            {
                received.Add(text);
            }
        });

        Assert.Single(received);
        Assert.Equal("主機關閉了連線", ex.Message);
    }

    // 主機送了 5 MB 的一則，讀到 4 MB 就停，不會一直吃記憶體
    [Fact]
    public async Task Read_TooLargeMessage_StopsAt4MB()
    {
        var socket = new EndlessSocket();

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(async () =>
        {
            await foreach (var _ in WebSocketEventStream.ReadAsync(socket, CancellationToken.None))
            {
            }
        });

        Assert.Equal("即時連線收到太大的資料", ex.Message);
        Assert.InRange(socket.Sent, WebSocketEventStream.MaxMessageSize, WebSocketEventStream.MaxMessageSize + (16 * 1024));
    }

    // async iterator 丟例外就結束了，不能讓一則看不懂的事件斷掉整條連線
    [Fact]
    public void ParseOrUnreadable_BrokenEvent_IsUnreadableInsteadOfThrowing()
    {
        Assert.IsType<UnreadableEvent>(WebSocketEventStream.ParseOrUnreadable("{壞掉"));
        Assert.IsType<UnreadableEvent>(WebSocketEventStream.ParseOrUnreadable("""{"event":"posted","data":{}}"""));
        Assert.IsType<Hello>(WebSocketEventStream.ParseOrUnreadable("""{"event":"hello"}"""));
        Assert.Null(WebSocketEventStream.ParseOrUnreadable("""{"event":"typing"}"""));
    }

    private static (WebSocketMessageType Type, byte[] Bytes) Text(string text) => (WebSocketMessageType.Text, Encoding.UTF8.GetBytes(text));

    private static (WebSocketMessageType Type, byte[] Bytes) Close() => (WebSocketMessageType.Close, []);

    // 一則訊息一直沒有結束，每次給滿整個 buffer。最多給到 5 MB
    private sealed class EndlessSocket : WebSocket
    {
        public long Sent { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            Assert.True(Sent < 5 * 1024 * 1024, "讀了超過 5 MB");
            buffer.AsSpan().Fill((byte)'a');
            Sent += buffer.Count;
            return Task.FromResult(new WebSocketReceiveResult(buffer.Count, WebSocketMessageType.Text, endOfMessage: false));
        }

        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // 只實作 ReadAsync 用到的 ReceiveAsync，其餘不會被呼叫
    private sealed class ScriptedSocket(params (WebSocketMessageType Type, byte[] Bytes)[] frames) : WebSocket
    {
        private int _next;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var (type, bytes) = frames[_next++];
            bytes.CopyTo(buffer.Array!, buffer.Offset);
            return Task.FromResult(new WebSocketReceiveResult(bytes.Length, type, endOfMessage: true));
        }

        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
