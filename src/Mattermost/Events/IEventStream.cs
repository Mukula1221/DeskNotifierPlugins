namespace DeskNotifier.Plugins.Mattermost.Events;

internal interface IEventStream
{
    /// <summary>連上、送認證，之後一則一則回傳。斷線時丟 WebSocketException。</summary>
    IAsyncEnumerable<ServerEvent> ListenAsync(Uri server, string token, CancellationToken ct);
}
