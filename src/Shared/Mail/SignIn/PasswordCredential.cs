using MailKit.Net.Imap;

namespace DeskNotifier.Plugins.Mail.SignIn;

/// <summary>使用者填的密碼，或網站產生的應用程式密碼。</summary>
internal sealed class PasswordCredential(string password) : MailCredential
{
    public string Password => password;

    public override async Task SignInAsync(ImapClient client, string account, CancellationToken ct)
    {
        // MailKit 用 SASL 登入失敗後，會自動改用 LOGIN 再送一次密碼。清掉 SASL 就只會送一次
        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync(account, password, ct);
    }
}
