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
        OwnVersion.Of(typeof(Mail2000Plugin)), new Version(1, 9, 0), "M3 5h18v14H3zM3 7l9 6 9-6", "#B45309");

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
        new("syncTrash", "刪除通知時把信移到資源回收筒", FieldKind.Toggle) { Help = "移回收件夾時，信也會移回原本的資料夾。" },
    ];

    /// <inheritdoc />
    protected override TimeSpan GetInterval(FieldValues values) =>
        TimeSpan.FromMinutes(values.Text("interval") == "5" ? 5 : 1);

    /// <inheritdoc />
    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        var values = request.Values;
        var settings = new MailSettings(values.Text("account"), values.List("skipFolders"), values.Url("server"));
        var checkpoint = request.Checkpoint;
        var moves = Checkpoint.Parse(checkpoint) is { HasUnfinishedMoves: true } unfinished ? unfinished : null;
        if (moves is not null && !values.Toggle("syncTrash"))
        {
            checkpoint = MailMover.Forget(moves).Serialize();
            moves = null;
        }

        var hasStarted = false;
        return await UseServerAsync(request, async server =>
        {
            // 上次沒搬完的先搬完再查信，不然搬到一半的信會被當成新信
            if (moves is not null)
            {
                var mover = new MailMover(server, state => request.SaveCheckpoint(state.Serialize()), request.Log) { OnListed = () => hasStarted = true };
                checkpoint = (await mover.ResumeAsync(moves, ct)).Serialize();
                request.SaveCheckpoint(checkpoint);
            }

            return await new MailPoller(server, settings, _time, request.Log) { OnListed = () => hasStarted = true }.PollAsync(checkpoint, ct);
        }, () => !hasStarted, ct);
    }

    // 沿用查詢時的連線。開關關著就不碰信箱（已讀同步的設計）
    protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        request.Values.Toggle("syncRead") && request.Session is IMailServer server
            ? new ReadSync(server, request.Log).ApplyAsync(request.Checkpoint!, changes, ct)
            : Task.FromResult(request.Checkpoint!);

    // 開關關著就不碰信箱（刪除同步的設計）
    protected override async Task<string> SyncTrashAsync(PollRequest request, IReadOnlyList<TrashChange> changes, CancellationToken ct)
    {
        if (!request.Values.Toggle("syncTrash") || Checkpoint.Parse(request.Checkpoint) is not { } checkpoint) return request.Checkpoint!;

        // 先記下來再動手，之後斷線或程式被關掉，下一輪查信之前會接著搬
        Save(MailMover.Want(checkpoint, changes));
        ct.ThrowIfCancellationRequested();

        return (await UseServerAsync(request, server => new MailMover(server, Save, request.Log).ResumeAsync(checkpoint, ct), () => true, ct)).Serialize();

        void Save(Checkpoint state)
        {
            checkpoint = state;
            request.SaveCheckpoint(state.Serialize());
        }
    }

    /// <summary>用沿用的連線做一件事，沒有的話登入。沿用的連線斷了，重新登入再做一次，只有這一次，再失敗就往外丟。</summary>
    /// <param name="canRetry">斷線之後可不可以再做一次。</param>
    private async Task<T> UseServerAsync<T>(PollRequest request, Func<IMailServer, Task<T>> work, Func<bool> canRetry, CancellationToken ct)
    {
        var values = request.Values;
        try
        {
            if (request.Session is IMailServer reused)
            {
                try
                {
                    return await work(reused);
                }
                catch (Exception e) when (canRetry() && !ct.IsCancellationRequested
                                          && MailErrors.Translate(e) is PluginUnreachableException)
                {
                    // 主機切斷閒置的連線時馬上重連，圖示才不會閃一下「連不上」
                    request.Log("沿用的連線斷了，重新連線");
                }
            }

            var server = _connect();

            // 先放進 Session 再登入，連到一半失敗或停止時才會被關掉
            // 換掉沿用的連線時，舊的會馬上 Dispose
            request.Session = server;
            request.Log("登入信箱");
            try
            {
                await server.SignInAsync(values.Url("server").Host, values.Text("account"), values.Secret("password") ?? "", ct);
            }
            catch
            {
                // 沒登入成功的連線不能留給下一輪用
                request.Session = null;
                throw;
            }

            return await work(server);
        }
        catch (Exception e) when (Translate(e, ct) is { } translated)
        {
            throw translated;
        }
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (fieldKey != "skipFolders") throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        var host = values.Url("server").Host;
        using var server = _connect();
        try
        {
            await server.SignInAsync(host, values.Text("account"), values.Secret("password") ?? "", ct);
            var folders = await server.ListFoldersAsync(ct);
            await server.SignOutAsync(ct);
            return FolderSelection.Choices(folders);
        }
        catch (Exception e) when (Translate(e, ct) is { } translated)
        {
            throw translated;
        }
    }

    /// <inheritdoc />
    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        if (MailFile.Parse(reference) is not { } file) return false;

        using var server = _connect();
        try
        {
            await server.SignInAsync(values.Url("server").Host, values.Text("account"), values.Secret("password") ?? "", ct);
            var isSaved = await MailFiles.SaveAsync(server, file, destination, ct);
            await server.SignOutAsync(ct);
            return isSaved;
        }
        catch (Exception e) when (Translate(e, ct) is { } translated)
        {
            throw translated;
        }
    }

    // 停止時 MailKit 可能先關掉連線，丟出來的是斷線而不是取消，要改成取消，主程式才不會以為連不上
    private static Exception? Translate(Exception error, CancellationToken ct) =>
        ct.IsCancellationRequested && error is not OperationCanceledException
            ? new OperationCanceledException("已停止", error, ct)
            : MailErrors.Translate(error);
}
