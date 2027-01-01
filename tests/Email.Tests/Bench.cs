using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Email.Tests;

/// <summary>一個假的信箱和連著它的插件。時間不會自己走。</summary>
internal sealed class Bench
{
    public const string Account = "ming@example.com";
    public const string Password = "abcd efgh ijkl mnop";

    public static readonly DateTimeOffset Start = new(2027, 1, 1, 1, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, string> _values = new()
    {
        ["service"] = "gmail", ["account"] = Account, ["interval"] = "1", ["skipTabs"] = "[]", ["skipFolders"] = "[]",
    };

    /// <param name="labelFirst">主機把這個資料夾列在收件匣前面。</param>
    public Bench(string? labelFirst = null)
    {
        if (labelFirst is not null) Mailbox.AddFolder(labelFirst);
        Mailbox.AddFolder("INBOX", FolderRole.Inbox);
        Plugin = new EmailPlugin(port =>
        {
            Ports.Add(port);
            return Mailbox.Connect();
        }, Time);
    }

    public FakeMailbox Mailbox { get; } = new();

    public FakeTimeProvider Time { get; } = new(Start);

    public EmailPlugin Plugin { get; }

    public List<int> Ports { get; } = [];

    /// <summary>只有這幾個欄位讀得到密碼。沒設的話每一家都有。</summary>
    public Dictionary<string, string>? Secrets { get; set; }

    public DateTimeOffset Now => Time.GetUtcNow();

    public FieldValues Values => new(new Dictionary<string, string>(_values), key => Secrets is null ? (key.EndsWith("Password", StringComparison.Ordinal) ? Password : null) : Secrets.GetValueOrDefault(key));

    public Bench Set(string key, string value)
    {
        _values[key] = value;
        return this;
    }

    public Bench Gmail() => AddFolders(("[Gmail]", FolderRole.Normal, false), ("[Gmail]/所有郵件", FolderRole.Virtual, true), ("[Gmail]/垃圾桶", FolderRole.Trash, true), ("[Gmail]/垃圾郵件", FolderRole.Junk, true));

    public Bench AddFolders(params (string Name, FolderRole Role, bool CanOpen)[] folders)
    {
        foreach (var (name, role, canOpen) in folders) Mailbox.AddFolder(name, role, canOpen);
        return this;
    }

    /// <summary>執行插件，第一輪查完之後做 <paramref name="act"/>，做完就停。</summary>
    public async Task<RecordingContext> RunAsync(Func<RecordingContext, Task>? act = null, string? checkpoint = null)
    {
        var context = new RecordingContext(Values, checkpoint);
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => Plugin.RunAsync(context, stop.Token));
        await Task.WhenAny(running, context.WaitForAsync(c => c.Contains("CatchUpFinished")));
        if (running.IsFaulted) await running;
        if (act is not null) await act(context);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        return context;
    }

    /// <summary>再查一輪。</summary>
    public async Task PollAgainAsync()
    {
        var before = Polls;
        await UntilAsync(() => Polls > before, () => Time.Advance(TimeSpan.FromMinutes(1)));
    }

    // 每一輪最後都會問資料夾的位置，用列資料夾的次數算幾輪
    private int Polls => Mailbox.Calls.Count(c => c.EndsWith(" ListFolders", StringComparison.Ordinal));

    public static async Task UntilAsync(Func<bool> isDone, Action? push = null)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!isDone())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("等了 10 秒還沒有等到");
            push?.Invoke();
            await Task.Delay(20);
        }
    }
}
