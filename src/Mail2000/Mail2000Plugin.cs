using DeskKit.Forms;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000;

/// <summary>Mail2000 的收件夾和自建資料夾有新信時跳通知。</summary>
public sealed class Mail2000Plugin : PollingNotifierPlugin
{
    private readonly Func<IMailServer> _connect;
    private readonly TimeProvider _time;

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public Mail2000Plugin() : this(() => new ImapMailServer(), TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的信箱換成假的。<paramref name="connect"/> 每次要開新連線都會呼叫一次。</summary>
    internal Mail2000Plugin(Func<IMailServer> connect, TimeProvider time) : base(time)
    {
        _connect = connect;
        _time = time;
    }

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "mail2000", "Mail2000", "收件夾和你自己建的資料夾有新信時跳通知。",
        OwnVersion.Of(typeof(Mail2000Plugin)), new Version(0, 16, 0), "M3 5h18v14H3zM3 7l9 6 9-6", "#B45309");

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
        new("syncRead", "已讀狀態同步到 Mail2000", FieldKind.Toggle),
    ];

    /// <inheritdoc />
    protected override TimeSpan GetInterval(FieldValues values) =>
        TimeSpan.FromMinutes(values.Text("interval") == "5" ? 5 : 1);

    /// <inheritdoc />
    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        var values = request.Values;
        var openUri = values.Url("server");
        var settings = new MailSettings(values.Text("account"), values.List("skipFolders"), openUri);
        var duringConnect = false;
        try
        {
            if (request.Session is IMailServer reused)
            {
                var poller = new MailPoller(reused, settings, _time, request.Log);
                try
                {
                    return await poller.PollAsync(request.Checkpoint, ct);
                }
                catch (Exception e) when (!poller.HasListedFolders && !ct.IsCancellationRequested
                                          && MailErrors.Translate(e, duringConnect: false) is PluginUnreachableException)
                {
                    // 主機切斷閒置的連線時同一輪重連一次，圖示才不會閃一下「連不上」
                    // 只重連這一次，重連後再失敗就往外丟
                    request.Log("沿用的連線斷了，重新連線");
                }
            }

            var server = _connect();

            // 先放進 Session 再登入，連到一半失敗或停止時才會被關掉
            // 換掉沿用的連線時，舊的會馬上 Dispose
            request.Session = server;
            request.Log("登入信箱");
            duringConnect = true;
            await server.SignInAsync(openUri.Host, settings.Account, values.Secret("password") ?? "", ct);
            duringConnect = false;
            return await new MailPoller(server, settings, _time, request.Log).PollAsync(request.Checkpoint, ct);
        }
        catch (Exception e) when (Translate(e, duringConnect, ct) is { } translated)
        {
            throw translated;
        }
    }

    // 沿用查詢時的連線。開關關著就不碰信箱（已讀同步的設計）
    protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        request.Values.Toggle("syncRead") && request.Session is IMailServer server
            ? new ReadSync(server, request.Log).ApplyAsync(request.Checkpoint!, changes, ct)
            : Task.FromResult(request.Checkpoint!);

    /// <inheritdoc />
    public override async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (fieldKey != "skipFolders") throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        var host = values.Url("server").Host;
        var duringConnect = true;
        using var server = _connect();
        try
        {
            await server.SignInAsync(host, values.Text("account"), values.Secret("password") ?? "", ct);
            duringConnect = false;
            var folders = await server.ListFoldersAsync(ct);
            await server.SignOutAsync(ct);
            return FolderSelection.Choices(folders);
        }
        catch (Exception e) when (Translate(e, duringConnect, ct) is { } translated)
        {
            throw translated;
        }
    }

    // 停止時 MailKit 可能先關掉連線，丟出來的是斷線而不是取消，要改成取消，主程式才不會以為連不上
    private static Exception? Translate(Exception error, bool duringConnect, CancellationToken ct) =>
        ct.IsCancellationRequested && error is not OperationCanceledException
            ? new OperationCanceledException("已停止", error, ct)
            : MailErrors.Translate(error, duringConnect);
}
