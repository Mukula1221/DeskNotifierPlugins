using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.Plugins.Mail.SignIn;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail;

/// <summary>連到哪個信箱主機、用什麼登入。</summary>
internal sealed record MailLogin(string Host, int Port, string Name, MailCredential Credential);

/// <summary>
/// 收信的插件共同的部分：登入、斷線重連、查新信、同步已讀和刪除、載入資料夾清單、下載附件。
/// 繼承的插件說明要連到哪裡，欄位的 Key 要用這裡的那幾個。
/// </summary>
public abstract class MailPlugin : PollingNotifierPlugin
{
    private protected const string IntervalKey = "interval";
    private protected const string SkipFoldersKey = "skipFolders";
    private protected const string SyncReadKey = "syncRead";
    private protected const string SyncTrashKey = "syncTrash";

    private readonly Func<int, IMailServer> _connect;
    private readonly TimeProvider _time;

    /// <param name="connect">用這個 port 開一條新的連線，還沒登入。測試時換成假的信箱。</param>
    private protected MailPlugin(Func<int, IMailServer> connect, TimeProvider time) : base(time)
    {
        _connect = connect;
        _time = time;
    }

    /// <exception cref="PluginSignInException">設定不能用，不要連線。</exception>
    private protected abstract MailLogin LoginOf(FieldValues values);

    private protected abstract MailSettings SettingsOf(FieldValues values);

    /// <summary>主機不收帳號或密碼時，畫面上的原因。</summary>
    private protected virtual string SignInRefused(FieldValues values) => MailErrors.SignInRefused;

    /// <inheritdoc />
    protected override TimeSpan GetInterval(FieldValues values) =>
        TimeSpan.FromMinutes(values.Text(IntervalKey) == "5" ? 5 : 1);

    /// <inheritdoc />
    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        var values = request.Values;
        var settings = SettingsOf(values);
        var checkpoint = request.Checkpoint;
        var moves = Checkpoint.Parse(checkpoint) is { HasUnfinishedMoves: true } unfinished ? unfinished : null;
        if (moves is not null && !values.Toggle(SyncTrashKey))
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
                var mover = new MailMover(server, state => request.SaveCheckpoint(state.Serialize()), request.Log) { Folders = settings.Folders, OnListed = () => hasStarted = true };
                checkpoint = (await mover.ResumeAsync(moves, ct)).Serialize();
                request.SaveCheckpoint(checkpoint);
            }

            return await new MailPoller(server, settings, _time, request.Log) { OnListed = () => hasStarted = true }.PollAsync(checkpoint, ct);
        }, () => !hasStarted, ct);
    }

    // 沿用查詢時的連線。開關關著就不碰信箱（已讀同步的設計）
    /// <inheritdoc />
    protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        request.Values.Toggle(SyncReadKey) && request.Session is IMailServer server
            ? new ReadSync(server, request.Log).ApplyAsync(request.Checkpoint!, changes, ct)
            : Task.FromResult(request.Checkpoint!);

    // 開關關著就不碰信箱（刪除同步的設計）
    /// <inheritdoc />
    protected override async Task<string> SyncTrashAsync(PollRequest request, IReadOnlyList<TrashChange> changes, CancellationToken ct)
    {
        if (!request.Values.Toggle(SyncTrashKey) || Checkpoint.Parse(request.Checkpoint) is not { } checkpoint) return request.Checkpoint!;

        // 先記下來再動手，之後斷線或程式被關掉，下一輪查信之前會接著搬
        Save(MailMover.Want(checkpoint, changes));
        ct.ThrowIfCancellationRequested();

        var folders = SettingsOf(request.Values).Folders;
        return (await UseServerAsync(request, server => new MailMover(server, Save, request.Log) { Folders = folders }.ResumeAsync(checkpoint, ct), () => true, ct)).Serialize();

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

            var login = LoginOf(request.Values);
            var server = _connect(login.Port);

            // 先放進 Session 再登入，連到一半失敗或停止時才會被關掉
            // 換掉沿用的連線時，舊的會馬上 Dispose
            request.Session = server;
            request.Log("登入信箱");
            try
            {
                await server.SignInAsync(login.Host, login.Name, login.Credential, ct);
            }
            catch
            {
                // 沒登入成功的連線不能留給下一輪用
                request.Session = null;
                throw;
            }

            return await work(server);
        }
        catch (Exception e) when (Translate(e, request.Values, ct) is { } translated)
        {
            throw translated;
        }
    }

    /// <inheritdoc />
    public override Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (fieldKey != SkipFoldersKey) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        return UseOnceAsync(values, async server => FolderSelection.Choices(await server.ListFoldersAsync(ct), SettingsOf(values).Folders), ct);
    }

    /// <inheritdoc />
    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct) =>
        MailFile.Parse(reference) is { } file && await UseOnceAsync(values, server => MailFiles.SaveAsync(server, file, destination, ct), ct);

    // 開一條新的連線，做完就登出
    private async Task<T> UseOnceAsync<T>(FieldValues values, Func<IMailServer, Task<T>> work, CancellationToken ct)
    {
        var login = LoginOf(values);
        using var server = _connect(login.Port);
        try
        {
            await server.SignInAsync(login.Host, login.Name, login.Credential, ct);
            var result = await work(server);
            await server.SignOutAsync(ct);
            return result;
        }
        catch (Exception e) when (Translate(e, values, ct) is { } translated)
        {
            throw translated;
        }
    }

    // 停止時 MailKit 可能先關掉連線，丟出來的是斷線而不是取消，要改成取消，主程式才不會以為連不上
    private Exception? Translate(Exception error, FieldValues values, CancellationToken ct) =>
        ct.IsCancellationRequested && error is not OperationCanceledException
            ? new OperationCanceledException("已停止", error, ct)
            : MailErrors.Translate(error, SignInRefused(values));
}
