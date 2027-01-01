using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Email;

/// <summary>Gmail、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信時跳通知。</summary>
public sealed class EmailPlugin : MailPlugin
{
    private const string ServiceKey = "service";
    private const string HostKey = "host";
    private const string WebKey = "web";
    private const string AccountKey = "account";
    private const string JunkKey = "junk";

    // 不是 https，主程式不會打開，通知上就沒有「打開網頁」
    private static readonly Uri NoWebsite = new("about:blank");

    // 值就是 Gmail 搜尋用的名稱，例如 category:promotions
    private static readonly SettingField SkipTabs = new("skipTabs", "不用跳通知的分頁", FieldKind.MultiChoice)
    {
        Default = """["promotions","social","forums"]""",
        Choices = [new("promotions", "促銷內容"), new("social", "社群網路"), new("forums", "論壇"), new("updates", "最新快訊")],
        VisibleWhen = new(ServiceKey, MailServices.Gmail.Key),
    };

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public EmailPlugin() : this(port => new ImapMailServer(port), TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的信箱換成假的。<paramref name="connect"/> 每次要開新連線都會呼叫一次。</summary>
    internal EmailPlugin(Func<int, IMailServer> connect, TimeProvider time) : base(connect, time)
    {
    }

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "email", "電子郵件", "Gmail、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信時跳通知。",
        OwnVersion.Of(typeof(EmailPlugin)), new Version(1, 9, 0), "M3 13h5l2 3h4l2-3h5M3 13l3-8h12l3 8v6H3z", "#0F766E");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new(ServiceKey, "信箱服務", FieldKind.Choice)
        {
            IsRequired = true, Default = MailServices.Gmail.Key,
            Choices = [.. MailServices.All.Select(s => new FieldChoice(s.Key, s.Label))],
        },

        // 主程式把密碼綁在身分欄位和網址上，主機不是身分的話，改了主機舊密碼還是會送出去
        new(HostKey, "收信主機", FieldKind.Text) { IsRequired = true, IsIdentity = true, Help = "例如 imap.example.com", VisibleWhen = new(ServiceKey, MailServices.Other.Key) },
        new(WebKey, "網頁版網址", FieldKind.Url) { Help = "通知的「打開網頁」會打開這裡，可以不填。", VisibleWhen = new(ServiceKey, MailServices.Other.Key) },
        new(AccountKey, "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        .. MailServices.All.Select(s => new SettingField(s.PasswordKey, s.PasswordLabel, FieldKind.Secret) { IsRequired = true, Help = s.PasswordHelp, VisibleWhen = new(ServiceKey, s.Key) }),
        new(IntervalKey, "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        SkipTabs,
        new(SkipFoldersKey, "不用跳通知的資料夾", FieldKind.MultiChoice) { LoadsChoices = true },
        new(JunkKey, "垃圾郵件也要通知", FieldKind.Toggle) { Help = "主旨前面會加「[垃圾郵件]」。" },
        new(SyncReadKey, "已讀狀態同步到信箱", FieldKind.Toggle),
        new(SyncTrashKey, "刪除通知時把信移到垃圾桶", FieldKind.Toggle) { Help = "移回收件夾時，信也會移回原本的資料夾。" },
    ];

    private protected override MailLogin LoginOf(FieldValues values)
    {
        var service = ServiceOf(values);
        var (host, port) = service.Host is { } known ? (known, ImapMailServer.DefaultPort)
            : MailHost.Parse(values.Text(HostKey)) ?? throw new PluginSignInException("請填收信主機，例如 imap.example.com");
        if (MailHost.IsOutlook(host)) throw new PluginSignInException("還不支援 Outlook.com 和 Microsoft 365");
        return new MailLogin(host, port, service.SignInName(AccountOf(values)), service.Password(values.Secret(service.PasswordKey) ?? ""));
    }

    private protected override MailSettings SettingsOf(FieldValues values)
    {
        var (service, account) = (ServiceOf(values), AccountOf(values));
        var web = service.Web ?? (values.Text(WebKey).Length > 0 ? values.Url(WebKey) : NoWebsite);
        return new MailSettings(account, values.List(SkipFoldersKey), web)
        {
            Folders = service.Folders,
            IncludesJunk = values.Toggle(JunkKey),
            SkippedTabs = service == MailServices.Gmail ? [.. SkipTabs.Choices.Select(c => c.Value).Intersect(values.List(SkipTabs.Key))] : [],
            OpenUriOf = service == MailServices.Gmail ? (mail, isJunk) => GmailAddress.Of(account, mail, isJunk) : null,
        };
    }

    private protected override string SignInRefused(FieldValues values) =>
        ServiceOf(values) is { IsGeneratedPassword: true } service ? $"{MailErrors.SignInRefused}，請確認填的是{(service.PasswordLabel[0] < 128 ? " " : "")}{service.PasswordLabel}" : MailErrors.SignInRefused;

    private static MailService ServiceOf(FieldValues values) => MailServices.Of(values.Text(ServiceKey));

    private static string AccountOf(FieldValues values) => values.Text(AccountKey).Trim();
}
