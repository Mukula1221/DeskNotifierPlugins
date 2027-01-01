namespace DeskNotifier.Plugins.Email.Services;

internal sealed class YahooService() : AppPasswordService("yahoo", "Yahoo")
{
    protected override string Host => "imap.mail.yahoo.com";

    protected override Uri Web { get; } = new("https://mail.yahoo.com");

    protected override string PasswordLabel => "應用程式密碼";

    protected override string PasswordHelp => "在 Yahoo 的「帳號安全性」頁面產生。有些帳號沒有這個選項，不能用。";
}
