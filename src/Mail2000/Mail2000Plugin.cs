using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.SignIn;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000;

/// <summary>Mail2000 的收件夾和自建資料夾有新信時跳通知。</summary>
public sealed class Mail2000Plugin : MailPlugin
{
    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public Mail2000Plugin() : this(() => new ImapMailServer(), TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的信箱換成假的。<paramref name="connect"/> 每次要開新連線都會呼叫一次。</summary>
    internal Mail2000Plugin(Func<IMailServer> connect, TimeProvider time) : base(_ => connect(), time)
    {
    }

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "mail2000", "Mail2000", "收件夾和你自己建的資料夾有新信時跳通知。",
        OwnVersion.Of(typeof(Mail2000Plugin)), new Version(1, 9, 0), "M3 5h18v14H3zM3 7l9 6 9-6", "#B45309");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "信箱網址", FieldKind.Url) { IsRequired = true, Help = "填你平常打開 Mail2000 網頁的網址。" },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
        new(IntervalKey, "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        new(SkipFoldersKey, "不用跳通知的資料夾", FieldKind.MultiChoice) { LoadsChoices = true },
        new(SyncReadKey, "已讀狀態同步到 Mail2000", FieldKind.Toggle),
        new(SyncTrashKey, "刪除通知時把信移到資源回收筒", FieldKind.Toggle) { Help = "移回收件夾時，信也會移回原本的資料夾。" },
    ];

    // 信箱的主機和網頁是同一台，IMAP 固定用 993
    private protected override MailLogin LoginOf(FieldValues values) =>
        new(values.Url("server").Host, ImapMailServer.DefaultPort, values.Text("account"), new PasswordCredential(values.Secret("password") ?? ""));

    private protected override MailSettings SettingsOf(FieldValues values) =>
        new(values.Text("account"), values.List(SkipFoldersKey), values.Url("server"));
}
