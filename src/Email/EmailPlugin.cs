using DeskKit.Forms;
using DeskNotifier.Plugins.Email.Services;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Email;

/// <summary>Gmail、Outlook、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信時跳通知。各家不一樣的地方在 <see cref="MailService"/>。</summary>
public sealed class EmailPlugin : MailPlugin
{
    internal const string AccountKey = "account";
    private const string JunkKey = "junk";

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
        "email", "電子郵件", "Gmail、Outlook、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信時跳通知。",
        OwnVersion.Of(typeof(EmailPlugin)), new Version(1, 11, 0), "M3 13h5l2 3h4l2-3h5M3 13l3-8h12l3 8v6H3z", "#0F766E");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new(MailService.ServiceKey, "信箱服務", FieldKind.Choice)
        {
            IsRequired = true, Default = MailServices.All[0].Key,
            Choices = [.. MailServices.All.Select(s => new FieldChoice(s.Key, s.Label) { Website = s.Website })],
        },
        .. MailServices.All.SelectMany(s => s.HostFields),
        new(AccountKey, "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        .. MailServices.All.Select(s => s.SignInField),
        new(IntervalKey, "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        .. MailServices.All.SelectMany(s => s.OwnFields),
        new(SkipFoldersKey, "不用跳通知的資料夾", FieldKind.MultiChoice) { LoadsChoices = true },
        new(JunkKey, "垃圾郵件也要通知", FieldKind.Toggle) { Help = "主旨前面會加「[垃圾郵件]」。" },
        new(SyncReadKey, "已讀狀態同步到信箱", FieldKind.Toggle),
        new(SyncTrashKey, "刪除通知時把信移到垃圾桶", FieldKind.Toggle) { Help = "移回收件夾時，信也會移回原本的資料夾。" },
    ];

    private protected override MailLogin LoginOf(FieldValues values) => ServiceOf(values).LoginOf(AccountOf(values), values);

    private protected override MailSettings SettingsOf(FieldValues values)
    {
        var (service, account) = (ServiceOf(values), AccountOf(values));
        var settings = new MailSettings(account, values.List(SkipFoldersKey), service.WebOf(account, values)) { Folders = service.Folders, IncludesJunk = values.Toggle(JunkKey) };
        return service.Adjust(settings, account, values);
    }

    private protected override string SignInRefused(FieldValues values) => ServiceOf(values).SignInRefused;

    private static MailService ServiceOf(FieldValues values) => MailServices.Of(values.Text(MailService.ServiceKey));

    private static string AccountOf(FieldValues values) => values.Text(AccountKey).Trim();
}
