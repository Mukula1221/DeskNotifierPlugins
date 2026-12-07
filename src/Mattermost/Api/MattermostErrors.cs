using System.Net.Sockets;
using System.Net.WebSockets;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Plugins.Mattermost.Api;

internal static class MattermostErrors
{
    // 不認得的例外回傳 null，呼叫端要往上拋，才不會把程式的 bug 當成連線問題
    public static string? Describe(Exception ex) => ex switch
    {
        TlsException or HttpRequestException { InnerException: TlsException } => "主機的憑證有問題",
        HttpRequestException { StatusCode: { } status } when (int)status >= 500 => ServerDown((int)status),
        HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => "Mattermost 回傳的資料太大",
        SocketException or IOException or TimeoutException or HttpRequestException or WebSocketException
            or TaskCanceledException { InnerException: TimeoutException }
            => "連不到主機，請確認有沒有連上公司網路或 VPN",
        _ => null,
    };

    public static string ServerDown(int statusCode) => $"主機暫時無法使用（HTTP {statusCode}）";
}
