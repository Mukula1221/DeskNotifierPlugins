using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Events;

internal sealed class WebSocketEventStream : IEventStream
{
    /// <summary>一則事件最大幾個 bytes。一則訊息最長 16383 字，4 MB 放得下訊息加上卡片。</summary>
    public const int MaxMessageSize = 4 * 1024 * 1024;

    public async IAsyncEnumerable<ServerEvent> ListenAsync(Uri server, string token, [EnumeratorCancellation] CancellationToken ct)
    {
        if (server.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("只接受 https 網址", nameof(server));
        }

        using var socket = new ClientWebSocket();
        // VPN 斷掉時連線不會馬上出錯，要靠定時確認才發現得了
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);

        var address = new UriBuilder(new Uri(server, "api/v4/websocket")) { Scheme = Uri.UriSchemeWss, Port = server.IsDefaultPort ? -1 : server.Port }.Uri;
        await socket.ConnectAsync(address, ct);

        var challenge = new { seq = 1, action = "authentication_challenge", data = new { token } };
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(challenge), WebSocketMessageType.Text, endOfMessage: true, ct);

        await foreach (var text in ReadAsync(socket, ct))
        {
            if (ParseOrUnreadable(text) is { } serverEvent)
            {
                yield return serverEvent;
            }
        }
    }

    // async iterator 丟出例外就結束了，呼叫端接住也沒辦法繼續聽。所以看不懂的事件改成回傳一個事件，連線不斷
    internal static ServerEvent? ParseOrUnreadable(string text)
    {
        try
        {
            return ServerEventParser.Parse(text);
        }
        catch (InvalidDataException)
        {
            return new UnreadableEvent();
        }
    }

    internal static async IAsyncEnumerable<string> ReadAsync(WebSocket socket, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var frame = await ReceiveAsync(socket, buffer, ct);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                // 主機重啟或踢掉連線時會送 Close。不能正常結束，不然呼叫端分不出是斷線還是自己取消
                throw new WebSocketException("主機關閉了連線");
            }

            // 太大的不讀完，斷線重連。重連後補漏會用 REST 拿到那則訊息，不會漏掉通知
            if (message.Length + frame.Count > MaxMessageSize) throw new PluginUnreachableException("即時連線收到太大的資料");
            message.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage)
            {
                // 一個中文字可能被切到兩段，要接完整才能解碼
                yield return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
            }
        }
    }

    private static async Task<WebSocketReceiveResult> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        try
        {
            return await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // 主機太久沒回應時，.NET 丟的是「取消」，但使用者並沒有取消
            throw new WebSocketException("主機沒有回應", ex);
        }
    }
}
