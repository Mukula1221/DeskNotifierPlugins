using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.SignIn;

namespace DeskNotifier.Plugins.Mail.Tests;

/// <summary>多數測試都用密碼登入，不用每次都包一層。</summary>
internal static class SignInExtensions
{
    public static Task SignInAsync(this IMailServer server, string host, string account, string password, CancellationToken ct) =>
        server.SignInAsync(host, account, new PasswordCredential(password), ct);
}
