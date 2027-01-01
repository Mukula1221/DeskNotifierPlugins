using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Email.Tests;

/// <summary>主機有「移動」的指令時，同一個資料夾的信一個指令搬完。</summary>
public class MoveMailTests
{
    private const string Project = "專案";
    private const string Trash = "[Gmail]/垃圾桶";

    private static readonly DateTimeOffset Now = new(2027, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeMailbox _mailbox = new FakeMailbox { MoveWay = MoveWay.Move }.AddFolder("INBOX", FolderRole.Inbox).AddFolder(Project, validity: 7).AddFolder(Trash, FolderRole.Trash, validity: 3);
    private readonly List<string> _log = [];
    private Checkpoint _saved = new(Now, new Dictionary<string, FolderPosition>(), [], []);

    private TrackedMail Deliver(string folder, string id)
    {
        var mail = new TrackedMail(folder, folder == Project ? 7u : 1u, _mailbox.Deliver(folder, Now, messageId: id));
        _saved = _saved with { Unread = [.. _saved.Unread, mail] };
        return mail;
    }

    // 每次存檔都真的寫成文字再讀回來，和程式被關掉之後一樣
    private void Save(Checkpoint checkpoint) => _saved = Checkpoint.Parse(checkpoint.Serialize())!;

    private void Want(bool isTrashed, params TrackedMail[] mails) => Save(MailMover.Want(_saved, [.. mails.Select(m => new TrashChange(m.Id, isTrashed))]));

    private async Task ResumeAsync(FakeMailServer? server = null) => Save(await new MailMover(server ?? _mailbox.Connect(), Save, _log.Add).ResumeAsync(_saved, CancellationToken.None));

    private async Task MoveAsync(bool isTrashed, params TrackedMail[] mails)
    {
        Want(isTrashed, mails);
        await ResumeAsync();
    }

    private int CallsTo(string method) => _mailbox.Calls.Count(c => c.Split(' ')[1] == method);

    private int CopiesOf(string id) => new[] { "INBOX", Project, Trash }.Sum(f => _mailbox.MailsIn(f).Count(m => m == id));

    [Fact]
    public async Task ManyMails_InOneFolder_MoveWithOneCommand_BothWays()
    {
        var mails = Enumerable.Range(1, 300).Select(i => Deliver("INBOX", $"m{i}")).ToArray();

        await MoveAsync(true, mails);

        Assert.Equal(1, CallsTo("Move"));
        Assert.Empty(_mailbox.MailsIn("INBOX"));
        Assert.Equal(300, _mailbox.MailsIn(Trash).Count);

        // 準備的指令也不會隨封數變多
        Assert.True(_mailbox.Calls.Count <= 4, string.Join('\n', _mailbox.Calls));

        await MoveAsync(false, mails);

        Assert.Equal(2, CallsTo("Move"));
        Assert.Equal(300, _mailbox.MailsIn("INBOX").Count);
        Assert.Empty(_mailbox.MailsIn(Trash));
        Assert.False(_saved.HasUnfinishedMoves);
        Assert.Empty(_log);

        // 複製再刪掉的那幾個指令一個都不能用，Gmail 從垃圾桶刪掉就救不回來
        Assert.Equal(0, CallsTo("Copy") + CallsTo("Delete") + CallsTo("MarkDeleted"));
    }

    [Fact]
    public async Task TwoFolders_TakeTwoCommands()
    {
        await MoveAsync(true, Deliver("INBOX", "a"), Deliver(Project, "b"), Deliver("INBOX", "c"));

        Assert.Equal(2, CallsTo("Move"));
        Assert.Equal(["a", "b", "c"], _mailbox.MailsIn(Trash).Order());
    }

    [Theory]
    [InlineData("GetPosition", false, true)]
    [InlineData("Move", false, true)]
    [InlineData("Move", true, true)]
    [InlineData("Move", false, false)]
    [InlineData("Move", true, false)]
    public async Task CutOffAnywhere_TheNextTryFinishes(string method, bool afterwards, bool isTrashed)
    {
        var (a, b) = (Deliver("INBOX", "a"), Deliver(Project, "b"));
        if (!isTrashed) await MoveAsync(true, a, b);
        Want(isTrashed, a, b);

        var server = _mailbox.Connect();
        if (afterwards) server.DropAfter(method);
        else server.DropBefore(method);
        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(server));
        Assert.Equal((1, 1), (CopiesOf("a"), CopiesOf("b")));
        await ResumeAsync();

        Assert.False(_saved.HasUnfinishedMoves);
        Assert.Equal(isTrashed ? ["a", "b"] : [], _mailbox.MailsIn(Trash).Order());
        Assert.Equal((1, 1), (CopiesOf("a"), CopiesOf("b")));
        Assert.Empty(_log);

        // 還找得到信在哪裡，再復原一次也可以
        await MoveAsync(false, a, b);
        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Equal(["b"], _mailbox.MailsIn(Project));
        Assert.Contains(a, _saved.Unread);
    }

    // 主機其實已經搬了，插件不知道。這時候按復原，不能以為還在原地就什麼都不做
    [Theory, InlineData(true), InlineData(false)]
    public async Task ChangedMindWhileInDoubt_EndsWhereTheUserWants(bool afterwards)
    {
        var mail = Deliver("INBOX", "a");
        Want(true, mail);
        var server = _mailbox.Connect();
        if (afterwards) server.DropAfter("Move");
        else server.DropBefore("Move");
        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(server));

        await MoveAsync(false, mail);

        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Empty(_mailbox.MailsIn(Trash));
        Assert.Contains(mail, _saved.Unread);
        Assert.False(_saved.HasUnfinishedMoves);
    }

    // 別人可以寄一封 Message-ID 一樣的信來，原本那封還在就不能認錯
    [Fact]
    public async Task InDoubt_ButTheMailIsStillThere_IgnoresALookalike()
    {
        var mail = Deliver("INBOX", "a");
        await MoveAsync(true, mail);
        Want(false, mail);
        var server = _mailbox.Connect();
        server.DropBefore("MoveCommand");
        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(server));
        _mailbox.Deliver("INBOX", Now, messageId: "a");

        await ResumeAsync();

        Assert.Empty(_mailbox.MailsIn(Trash));
        Assert.Equal(["a", "a"], _mailbox.MailsIn("INBOX"));
    }

    [Fact]
    public async Task SomeAreGone_TheOthersStillMove()
    {
        var (a, b, c) = (Deliver("INBOX", "a"), Deliver("INBOX", "b"), Deliver("INBOX", "c"));
        _mailbox.RemoveMail("INBOX", b.Uid);
        _mailbox.SetFlags("INBOX", c.Uid, isDeleted: true);

        await MoveAsync(true, a, b, c);

        Assert.Equal(["a"], _mailbox.MailsIn(Trash));
        Assert.Equal(["INBOX：2 封信已經不在了，沒有搬"], _log);
        Assert.False(_saved.HasUnfinishedMoves);
    }

    [Fact]
    public async Task HostDoesNotSayTheNewNumbers_FindsThemByMessageId()
    {
        _mailbox.HidesNewNumbers = true;
        var (a, b) = (Deliver("INBOX", "a"), Deliver("INBOX", "b"));

        await MoveAsync(true, a, b);
        Assert.Equal(Trash, _saved.LocationOf(a).Folder);
        await MoveAsync(false, a, b);

        Assert.Equal(["a", "b"], _mailbox.MailsIn("INBOX").Order());
        Assert.Empty(_log);
    }

    // 主機只搬了一部分：搬好的記下來，剩下的下一輪再搬
    [Fact]
    public async Task OnlySomeWereMoved_TheRestIsTriedAgain()
    {
        _mailbox.MovesAtMost = 2;
        var mails = new[] { Deliver("INBOX", "a"), Deliver("INBOX", "b"), Deliver("INBOX", "c") };

        await MoveAsync(true, mails);
        Assert.Equal(["a", "b"], _mailbox.MailsIn(Trash));
        Assert.True(_saved.HasUnfinishedMoves);

        await ResumeAsync();
        Assert.Equal(["a", "b", "c"], _mailbox.MailsIn(Trash));
        Assert.False(_saved.HasUnfinishedMoves);
    }

    [Fact]
    public async Task Refused_LeavesTheMail_AndLogsOnce()
    {
        _mailbox.RefusesToMove = true;
        var mail = Deliver("INBOX", "a");

        await MoveAsync(true, mail);

        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Equal([$"INBOX：主機不給搬到「{Trash}」，1 封信沒有搬"], _log);
        Assert.False(_saved.HasUnfinishedMoves);
    }

    [Fact]
    public async Task FolderRebuilt_LeavesTheMail()
    {
        var mail = Deliver("INBOX", "a");
        _mailbox.SetValidity("INBOX", 99);

        await MoveAsync(true, mail);

        Assert.Equal(["INBOX：資料夾重建過或打不開，1 封信沒有搬"], _log);
        Assert.False(_saved.HasUnfinishedMoves);
    }

    // Gmail 沒有移動的指令時，寧可不搬
    [Fact]
    public async Task NoSafeWay_DoesNotTouchTheMailbox()
    {
        _mailbox.MoveWay = MoveWay.None;
        await MoveAsync(true, Deliver("INBOX", "a"), Deliver(Project, "b"));

        Assert.Equal(["主機沒有移動的指令，2 封信沒有搬"], _log);
        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Equal(0, CallsTo("Move") + CallsTo("Copy") + CallsTo("Delete"));
        Assert.False(_saved.HasUnfinishedMoves);
    }

    // 1.4.0 的 Mail2000 插件存的檔沒有 attempt 這一欄
    [Fact]
    public void Checkpoint_ReadsOldFiles_AndKeepsTheAttempt()
    {
        var mail = new TrackedMail("INBOX", 1, 5);
        var attempt = new MoveAttempt(Trash, new FolderPosition(3, 40), "hash");
        var checkpoint = _saved with { Moves = [new MailMove(mail, mail, true) { Attempt = attempt }, new MailMove(mail with { Uid = 6 }, mail with { Uid = 6 }, true) { Attempt = attempt with { MessageId = null } }] };

        var written = checkpoint.Serialize();
        Assert.Equal(checkpoint.Moves, Checkpoint.Parse(written)!.Moves);
        Assert.True(Checkpoint.Parse(written)!.HasUnfinishedMoves);

        var old = System.Text.Json.Nodes.JsonNode.Parse(written)!;
        foreach (var move in old["moves"]!.AsArray()) move!.AsObject().Remove("attempt");
        Assert.All(Checkpoint.Parse(old.ToJsonString())!.Moves, m => Assert.Null(m.Attempt));
    }
}
