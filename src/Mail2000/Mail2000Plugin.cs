using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000;

/// <summary>Mail2000 的收件夾和自建資料夾有新信時跳通知。</summary>
public sealed class Mail2000Plugin : PollingNotifierPlugin
{
    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public Mail2000Plugin()
    {
    }

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "mail2000", "Mail2000", "收件夾和你自己建的資料夾有新信時跳通知。",
        new Version(0, 1, 0), new Version(0, 1, 0), "M3 5h18v14H3zM3 7l9 6 9-6", "#B45309");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "信箱網址", FieldKind.Url) { IsRequired = true, Help = "填你平常打開 Mail2000 網頁的網址。" },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
        new("interval", "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        new("skipFolders", "不用跳通知的資料夾", FieldKind.MultiChoice) { LoadsChoices = true },
    ];

    /// <inheritdoc />
    protected override TimeSpan GetInterval(FieldValues values) =>
        TimeSpan.FromMinutes(values.Text("interval") == "5" ? 5 : 1);

    /// <inheritdoc />
    protected override Task<PollResult> PollAsync(PollRequest request, CancellationToken ct) => throw new NotImplementedException();

    /// <inheritdoc />
    public override Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        throw new NotImplementedException();
}
