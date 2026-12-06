using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>Mattermost 有人私訊、提到你，或回覆你追蹤的討論串時跳通知。</summary>
public sealed class MattermostPlugin : INotifierPlugin
{
    /// <inheritdoc />
    public PluginInfo Info { get; } = new(
        "mattermost", "Mattermost", "Mattermost 有人私訊你、提到你，或回覆你追蹤的討論串時跳通知。",
        new Version(0, 1, 0), new Version(0, 1, 0), "M4 4h16v12H9l-5 4z", "#1E325C");

    /// <inheritdoc />
    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "伺服器網址", FieldKind.Url) { IsRequired = true },
        new("account", "帳號", FieldKind.Text)
        {
            IsRequired = true, IsIdentity = true,
            Help = "工具開著時，Mattermost 會顯示你在線上。手機推播設成只有離線時才推，就會收不到。",
        },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
        new("threads", "討論串有新回覆時通知", FieldKind.Toggle) { Default = "true" },
        new("channels", "這些頻道的每則訊息都通知", FieldKind.MultiChoice) { LoadsChoices = true },
    ];

    /// <inheritdoc />
    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        throw new NotImplementedException();

    /// <inheritdoc />
    public Task RunAsync(IPluginContext context, CancellationToken ct) => throw new NotImplementedException();
}
