using System.Net.Sockets;
using DeskNotifier.PluginSdk;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Plugins.Mail.Imap;

internal static class MailErrors
{
    public const string SignInRefused = "帳號或密碼錯誤";

    // 回傳要丟的例外；cancellation 和看不懂的例外回傳 null，呼叫端原樣往外丟。
    // 不認得的例外不能硬轉，不然程式的 bug 會被當成連線問題。
    public static Exception? Translate(Exception error, string signInRefused = SignInRefused) => error switch
    {
        AuthenticationException => new PluginSignInException(signInRefused, error),
        // MailKit 把加密連線建立期間的所有失敗都包成 SslHandshakeException，訊息是一大段英文，不能直接給使用者看
        SslHandshakeException or TlsException
            => new PluginUnreachableException("信箱主機的憑證有問題：憑證無法驗證", error),
        TaskCanceledException { InnerException: TimeoutException } => Unreachable(error),
        OperationCanceledException => null,
        SocketException or IOException or ImapProtocolException or ServiceNotConnectedException or TimeoutException
            => Unreachable(error),
        _ => null,
    };

    private static PluginUnreachableException Unreachable(Exception error) =>
        new(Reasons.CannotConnect, error);
}
