using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Email.Tests;

/// <summary>整個插件接到會說真的 IMAP 協定的假 Gmail。Gmail 的每個資料夾看到的是同一封信。</summary>
public sealed class GmailMoveTests : IDisposable
{
    private const ulong First = 0x18f0abcdef000000;

    private readonly FakeImapServer _server = new() { IsGmail = true };
    private readonly FakeFolder _inbox;
    private readonly FakeFolder _label;
    private readonly FakeFolder _trash;
    private readonly FakeFolder _junk;
    private readonly FakeTimeProvider _time = new(Bench.Start);

    public GmailMoveTests()
    {
        _inbox = _server.AddFolder("INBOX");
        _server.AddFolder("[Gmail]", @"\Noselect");
        _server.AddFolder("[Gmail]/全部郵件", @"\All");
        _server.AddFolder("[Gmail]/重要郵件");
        _trash = _server.AddFolder("[Gmail]/垃圾桶", @"\Trash");
        _junk = _server.AddFolder("[Gmail]/垃圾郵件", @"\Junk");
        _label = _server.AddFolder("專案");
    }

    public void Dispose() => _server.Dispose();

    private FakeMail Mail(uint uid, string? category = null) => new(uid, $"mail {uid}", MessageId: $"{uid}@example.com", SentAt: _time.GetUtcNow(), ReceivedAt: _time.GetUtcNow(), Categories: category is null ? null : [category], GmailId: First + uid);

    private async Task<RecordingContext> RunAsync(string? checkpoint, Func<RecordingContext, Task>? act = null)
    {
        var plugin = new EmailPlugin(_ => LocalMailServer.Connect(_server.Port), _time);
        var values = new FieldValues(
            new Dictionary<string, string> { ["service"] = "gmail", ["account"] = "ming@example.com", ["interval"] = "1", ["skipTabs"] = """["promotions"]""", ["skipFolders"] = "[]", ["junk"] = "true", ["syncTrash"] = "true" },
            _ => "right");
        var context = new RecordingContext(values, checkpoint);
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => plugin.RunAsync(context, stop.Token));
        await Task.WhenAny(running, context.WaitForAsync(c => c.Contains("CatchUpFinished")));
        if (running.IsFaulted) await running;
        if (act is not null) await act(context);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        return context;
    }

    private int Moves => _server.Commands.Count(c => c.StartsWith("UID MOVE", StringComparison.Ordinal));

    private static List<uint> Uids(FakeFolder folder)
    {
        lock (folder.Mails) return [.. folder.Mails.Select(m => m.Uid)];
    }

    private static Task ChangeAsync(RecordingContext context, bool isTrashed, IEnumerable<NotificationItem> items, Func<bool> isDone)
    {
        foreach (var item in items) context.AddTrashChange(new TrashChange(item.Id, isTrashed));
        return Bench.UntilAsync(isDone);
    }

    [Fact]
    public async Task TrashRestoreAndTrashAgain_KeepsTheLabel_AndNeverNotifiesAgain()
    {
        var checkpoint = (await RunAsync(null)).Checkpoint;
        _time.Advance(TimeSpan.FromMinutes(1));
        _inbox.Add(Mail(1), Mail(2), Mail(3, "promotions"));
        _label.Add(Mail(1));
        _junk.Add(Mail(4));

        var first = await RunAsync(checkpoint, async context =>
        {
            Assert.Equal(["[垃圾郵件] mail 4", "mail 1", "mail 2"], context.Items.Select(i => i.Body.Split('\n')[0]).Order(StringComparer.Ordinal));
            var items = context.Items;
            await ChangeAsync(context, true, items, () => _trash.Mails.Count == 3);
            Assert.Equal([3u], Uids(_inbox));
            Assert.Empty(_label.Mails);
            Assert.Empty(_junk.Mails);

            await ChangeAsync(context, false, items, () => _trash.Mails.Count == 0);
            await Bench.UntilAsync(() => _inbox.Mails.Count == 3 && _label.Mails.Count == 1 && _junk.Mails.Count == 1);

            await ChangeAsync(context, true, items.Take(1), () => _trash.Mails.Count == 1);
            await ChangeAsync(context, false, items.Take(1), () => _trash.Mails.Count == 0);
        });

        _time.Advance(TimeSpan.FromMinutes(1));
        var second = await RunAsync(first.Checkpoint);

        Assert.Empty(second.Items);
        Assert.DoesNotContain(second.Calls, c => c.StartsWith("MarkDeleted", StringComparison.Ordinal) || c.StartsWith("MarkRead", StringComparison.Ordinal));
        Assert.DoesNotContain(_server.Commands, c => c.Contains(@"\Deleted", StringComparison.OrdinalIgnoreCase) || c.Contains("EXPUNGE", StringComparison.Ordinal) || c.Contains("COPY", StringComparison.Ordinal));
    }

    // 編號不連續，指令會變很長。還是要一個指令搬完
    [Fact]
    public async Task AThousandScatteredMails_MoveWithOneCommand()
    {
        var uids = Enumerable.Range(1, 1000).Select(i => (uint)(1_000_000 + i * 2)).ToList();
        _inbox.Add([.. uids.Select(uid => Mail(uid))]);
        using var imap = new ImapMailServer(_server.Port, (_, _, _, _) => true);
        await imap.SignInAsync("127.0.0.1", "ming", "right", CancellationToken.None);
        Assert.Equal(MoveWay.Move, imap.MoveWay);

        IReadOnlyDictionary<uint, string?>? told = null;
        var moved = await imap.MoveAsync("INBOX", 1, uids, "[Gmail]/垃圾桶", here => told = here, CancellationToken.None);

        Assert.Equal(1000, told!.Count);
        Assert.Equal(1000, moved!.Count);
        Assert.Equal(1000, _trash.Mails.Count);
        Assert.Empty(_inbox.Mails);
        Assert.Equal(1, Moves);
    }

    [Fact]
    public async Task MoveWay_DependsOnWhatTheHostCanDo()
    {
        foreach (var (isGmail, cannotMove, expected) in new[] { (true, false, MoveWay.Move), (true, true, MoveWay.None), (false, false, MoveWay.Copy) })
        {
            using var server = new FakeImapServer { IsGmail = isGmail, LacksMove = cannotMove };
            server.AddFolder("INBOX");
            using var imap = new ImapMailServer(server.Port, (_, _, _, _) => true);
            await imap.SignInAsync("127.0.0.1", "ming", "right", CancellationToken.None);
            Assert.Equal(expected, imap.MoveWay);
        }
    }

    [Fact]
    public async Task Refused_OrRebuilt_MovesNothing()
    {
        _inbox.Add(Mail(1));
        using var imap = new ImapMailServer(_server.Port, (_, _, _, _) => true);
        await imap.SignInAsync("127.0.0.1", "ming", "right", CancellationToken.None);

        Assert.Null(await imap.MoveAsync("INBOX", 99, [1], "[Gmail]/垃圾桶", _ => Assert.Fail("資料夾重建過，不能說要搬"), CancellationToken.None));
        _server.MoveRefused = true;
        Assert.Null(await imap.MoveAsync("INBOX", 1, [1], "[Gmail]/垃圾桶", _ => { }, CancellationToken.None));
        Assert.Equal([1u], Uids(_inbox));
    }
}
