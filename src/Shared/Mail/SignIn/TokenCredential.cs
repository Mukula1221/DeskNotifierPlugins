using MailKit.Net.Imap;
using MailKit.Security;

namespace DeskNotifier.Plugins.Mail.SignIn;

/// <summary>在瀏覽器登入之後拿到的通行碼，大約一小時就失效。</summary>
internal sealed class TokenCredential(string token) : MailCredential
{
    public override Task SignInAsync(ImapClient client, string account, CancellationToken ct) =>
        client.AuthenticateAsync(new SaslMechanismOAuth2(account, token), ct);
}
