using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.SignIn;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>其他支援 IMAP 的信箱，主機由使用者填。</summary>
internal sealed class OtherService() : MailService("other", "其他")
{
    private const string HostKey = "host";
    private const string WebKey = "web";
    private const string PasswordKey = "otherPassword";

    // 不是 https，主程式不會打開，通知上就沒有「打開網頁」
    private static readonly Uri NoWebsite = new("about:blank");

    public override IReadOnlyList<SettingField> HostFields =>
    [
        // 主程式把密碼綁在身分欄位和網址上，主機不是身分的話，改了主機舊密碼還是會送出去
        new(HostKey, "收信主機", FieldKind.Text) { IsRequired = true, IsIdentity = true, Help = "例如 imap.example.com", VisibleWhen = WhenChosen },
        new(WebKey, "網頁版網址", FieldKind.Url) { Help = "通知的「打開網頁」會打開這裡，可以不填。", VisibleWhen = WhenChosen },
    ];

    public override SettingField SignInField => new(PasswordKey, "密碼", FieldKind.Secret) { IsRequired = true, VisibleWhen = WhenChosen };

    public override MailLogin LoginOf(string account, FieldValues values)
    {
        var (host, port) = MailHost.Parse(values.Text(HostKey)) ?? throw new PluginSignInException("請填收信主機，例如 imap.example.com");
        if (MailHost.IsOutlook(host)) throw new PluginSignInException("請在「信箱服務」選 Outlook");
        return new MailLogin(host, port, account, new PasswordCredential(values.Secret(PasswordKey) ?? ""));
    }

    public override Uri WebOf(string account, FieldValues values) => values.Text(WebKey).Length > 0 ? values.Url(WebKey) : NoWebsite;
}
