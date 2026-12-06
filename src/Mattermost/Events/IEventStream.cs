namespace DeskNotifier.Plugins.Mattermost.Events;

internal interface IEventStream
{
    /// <summary>
    /// 連上、送認證，之後一則一則回傳。只有 <paramref name="ct"/> 取消時才會正常結束。
    /// 斷線（包含主機關閉連線）丟 WebSocketException。
    /// 單則事件看不懂時回傳 <see cref="UnreadableEvent"/>，連線不斷。
    /// </summary>
    IAsyncEnumerable<ServerEvent> ListenAsync(Uri server, string token, CancellationToken ct);
}
