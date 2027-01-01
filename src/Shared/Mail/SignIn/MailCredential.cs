using MailKit.Net.Imap;

namespace DeskNotifier.Plugins.Mail.SignIn;

/// <summary>用什麼登入信箱。故意不是 record：record 的 ToString 會印出密碼。</summary>
internal abstract class MailCredential
{
    /// <summary>連上主機之後登入，只送一次。連續失敗可能讓帳號被鎖住。</summary>
    /// <exception cref="MailKit.Security.AuthenticationException">主機拒絕。</exception>
    public abstract Task SignInAsync(ImapClient client, string account, CancellationToken ct);
}
