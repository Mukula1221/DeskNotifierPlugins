using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.SignIn;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>主機固定，用網站產生的密碼登入的服務。</summary>
internal abstract class AppPasswordService(string key, string label) : MailService(key, label)
{
    protected abstract string Host { get; }

    protected abstract Uri Web { get; }

    protected abstract string PasswordLabel { get; }

    protected abstract string PasswordHelp { get; }

    public override SettingField SignInField => new(PasswordKey, PasswordLabel, FieldKind.Secret) { IsRequired = true, Help = PasswordHelp, VisibleWhen = WhenChosen };

    // 中文和英文中間空一格
    public override string SignInRefused => $"{MailErrors.SignInRefused}，請確認填的是{(char.IsAscii(PasswordLabel[0]) ? " " : "")}{PasswordLabel}";

    private string PasswordKey => Key + "Password";

    public override MailLogin LoginOf(string account, FieldValues values) =>
        new(Host, ImapMailServer.DefaultPort, SignInName(account), new PasswordCredential(WithoutSpaces(values.Secret(PasswordKey) ?? "")));

    public override Uri? Website => Web;

    public override Uri WebOf(string account, FieldValues values) => Web;

    /// <summary>登入時送出去的名稱。</summary>
    protected virtual string SignInName(string account) => account;

    // 網站上四個字一組，複製下來中間會有空白
    private static string WithoutSpaces(string password) => string.Concat(password.Where(c => !char.IsWhiteSpace(c)));
}
