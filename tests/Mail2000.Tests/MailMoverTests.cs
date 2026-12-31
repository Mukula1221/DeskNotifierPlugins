using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public sealed class MailMoverTests
{
    private const string Project = "專案";
    private const string Trash = "回收筒";

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeMailbox _mailbox = new FakeMailbox().AddFolder("INBOX", FolderRole.Inbox).AddFolder(Project, validity: 7).AddFolder(Trash, FolderRole.Trash, validity: 3);
    private readonly List<string> _log = [];
    private Checkpoint _saved = new(Now, new Dictionary<string, FolderPosition>(), [], []);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TrackedMail Deliver(string folder, string id, bool isSeen = false)
    {
        var mail = new TrackedMail(folder, folder == Project ? 7u : 1u, _mailbox.Deliver(folder, Now, messageId: id, isSeen: isSeen));
        if (!isSeen) _saved = _saved with { Unread = [.. _saved.Unread, mail] };
        return mail;
    }

    // 每次存檔都真的寫成文字再讀回來，和程式被關掉之後一樣
    private void Save(Checkpoint checkpoint) => _saved = Checkpoint.Parse(checkpoint.Serialize())!;

    private void Want(bool isTrashed, params TrackedMail[] mails) => Save(MailMover.Want(_saved, [.. mails.Select(m => new TrashChange(m.Id, isTrashed))]));

    private async Task ResumeAsync(FakeMailServer? server = null) => Save(await new MailMover(server ?? _mailbox.Connect(), Save, _log.Add).ResumeAsync(_saved, Ct));

    private async Task MoveAsync(bool isTrashed, params TrackedMail[] mails)
    {
        Want(isTrashed, mails);
        await ResumeAsync();
    }

    private int CopiesOf(string id) => new[] { "INBOX", Project, Trash }.Sum(f => _mailbox.MailsIn(f).Count(m => m == id));

    [Fact]
    public async Task ToTrash_FromAnyFolder_AndBackHome()
    {
        var (a, b, c) = (Deliver("INBOX", "a"), Deliver(Project, "b"), Deliver("INBOX", "c", isSeen: true));
        Deliver("INBOX", "stays");

        await MoveAsync(true, a, b, c);

        Assert.Equal(["stays"], _mailbox.MailsIn("INBOX"));
        Assert.Empty(_mailbox.MailsIn(Project));
        Assert.Equal(["a", "b", "c"], _mailbox.MailsIn(Trash).Order());

        // 不再追蹤，不然下一輪找不到就當成來源刪掉了，回收桶裡的通知會永久刪除
        Assert.DoesNotContain(a, _saved.Unread);
        Assert.Equal(Trash, _saved.LocationOf(b).Folder);

        await MoveAsync(false, a, b, c);

        Assert.Equal(["a", "c", "stays"], _mailbox.MailsIn("INBOX").Order());
        Assert.Equal(["b"], _mailbox.MailsIn(Project));
        Assert.Empty(_mailbox.MailsIn(Trash));

        // 還沒看過的接著追蹤，用原本的識別碼。看過的不用
        Assert.Contains(a, _saved.Unread);
        Assert.Contains(b, _saved.Unread);
        Assert.DoesNotContain(c, _saved.Unread);
        Assert.NotEqual(a, _saved.LocationOf(a));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task TrashAndRestore_ManyTimes_EndsWhereTheUserLeftIt()
    {
        var mail = Deliver(Project, "a");
        for (var i = 0; i < 3; i++)
        {
            await MoveAsync(true, mail);
            Assert.Equal(["a"], _mailbox.MailsIn(Trash));
            await MoveAsync(false, mail);
            Assert.Equal(["a"], _mailbox.MailsIn(Project));
        }

        Assert.Equal(1, CopiesOf("a"));
        Assert.Single(_saved.Moves);
    }

    // 還沒搬就按復原：信箱不用動，繼續追蹤
    [Fact]
    public async Task RestoredBeforeMoving_LeavesTheMailboxAlone()
    {
        var mail = Deliver("INBOX", "a");
        Want(true, mail);
        Want(false, mail);
        await ResumeAsync();

        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains(" Copy ", StringComparison.Ordinal) || c.Contains(" Delete ", StringComparison.Ordinal));
        Assert.Contains(mail, _saved.Unread);
        Assert.Empty(_saved.Moves);
    }

    // 沒有搬過的，例如打開開關之前就刪掉的
    [Fact]
    public async Task RestoringAMailWeNeverMoved_DoesNothing()
    {
        var mail = Deliver("INBOX", "a");

        Save(MailMover.Want(_saved, [new TrashChange(mail.Id, false), new TrashChange("看不懂的編號", true)]));
        await ResumeAsync();

        Assert.Empty(_saved.Moves);
        Assert.Empty(_mailbox.Calls);
    }

    public static TheoryData<string, bool, bool> Drops()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var isTrashed in new[] { true, false })
        {
            foreach (var method in new[] { "ListFolders", "Identify", "GetPosition", "Copy", "IdentifySince", "Delete" }) data.Add(method, false, isTrashed);
            foreach (var method in new[] { "Identify", "Copy", "IdentifySince", "Delete" }) data.Add(method, true, isTrashed);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Drops))]
    public async Task CutOffAnywhere_NeverLosesTheMail_AndTheNextTryFinishes(string method, bool afterwards, bool isTrashed)
    {
        var (mail, other) = (Deliver(Project, "a"), Deliver(Project, "b"));
        if (!isTrashed) await MoveAsync(true, mail, other);
        Want(isTrashed, mail, other);
        var broken = _mailbox.Connect();
        if (afterwards) broken.DropAfter(method);
        else broken.DropBefore(method);

        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(broken));
        Assert.True(CopiesOf("a") >= 1 && CopiesOf("b") >= 1, "斷線之後信不見了");
        if (isTrashed) Assert.DoesNotContain(mail, _saved.Unread);

        await ResumeAsync();
        Assert.Equal(["a", "b"], _mailbox.MailsIn(isTrashed ? Trash : Project).Order());
        Assert.Equal((1, 1), (CopiesOf("a"), CopiesOf("b")));
        Assert.True(_saved.Moves.All(m => m.IsDone));
    }

    [Fact]
    public async Task HostSaysCopied_ButDidNot_KeepsTheOriginal()
    {
        var mail = Deliver("INBOX", "a");
        _mailbox.PretendsToCopy = true;

        await MoveAsync(true, mail);

        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains(" Delete ", StringComparison.Ordinal));
        Assert.Equal(["INBOX：1 封信複製到「回收筒」之後找不到，沒有搬"], _log);
        Assert.Empty(_saved.Moves);
    }

    [Fact]
    public async Task MailsThatCannotBeMoved_AreLoggedOnce_AndOthersStillMove()
    {
        var (gone, unnamed, rebuilt, good) = (Deliver("INBOX", "gone"), Deliver("INBOX", " "), Deliver(Project, "rebuilt"), Deliver("INBOX", "good"));
        _mailbox.RemoveMail("INBOX", gone.Uid);
        _mailbox.SetValidity(Project, 8);

        await MoveAsync(true, gone, unnamed, rebuilt, good);

        Assert.Equal([" "], _mailbox.MailsIn("INBOX"));
        Assert.Equal(["rebuilt"], _mailbox.MailsIn(Project));
        Assert.Equal(["good"], _mailbox.MailsIn(Trash));
        Assert.Equal(["INBOX：1 封信已經不在了，沒有搬", "INBOX：1 封信沒有 Message-ID，認不出來，沒有搬", "專案：資料夾重建過或打不開，1 封信沒有搬"], _log.Order(StringComparer.Ordinal));

        _log.Clear();
        await ResumeAsync();
        Assert.Empty(_log);
    }

    [Fact]
    public async Task NoTrashFolder_OrRefused_LeavesTheMail()
    {
        var mail = Deliver("INBOX", "a");
        _mailbox.Break(Trash);
        await MoveAsync(true, mail);
        Assert.Equal(["INBOX：主機不給搬到「回收筒」，1 封信沒有搬"], _log);

        _log.Clear();
        _mailbox.RemoveFolder(Trash);
        _mailbox.AddFolder("別的");
        await MoveAsync(true, mail);
        Assert.Equal(["找不到資源回收筒，1 封信沒有搬"], _log);
        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Empty(_saved.Moves);
    }

    // 舊版不認得「回收筒」這個名稱，主機又沒有標出來的話，裡面的信也會跳通知
    [Fact]
    public async Task MailAlreadyInTheTrash_StaysThere()
    {
        var mail = new TrackedMail(Trash, 3, _mailbox.Deliver(Trash, Now, messageId: "a"));
        await MoveAsync(true, mail);

        Assert.Equal(["a"], _mailbox.MailsIn(Trash));
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains(" Copy ", StringComparison.Ordinal));
        Assert.Empty(_saved.Moves);
        Assert.Empty(_log);
    }

    // 在網頁清空資源回收筒之後按復原，信救不回來，通知照樣回收件夾
    [Fact]
    public async Task Restore_WhenTheTrashWasEmptied_OnlyLogs()
    {
        var mail = Deliver("INBOX", "a");
        await MoveAsync(true, mail);
        _mailbox.RemoveMail(Trash, _saved.LocationOf(mail).Uid);

        await MoveAsync(false, mail);

        Assert.Equal(["回收筒：1 封信已經不在了，沒有搬"], _log);
        Assert.True(_saved.Moves.All(m => m.IsDone));
    }

    // 複製好、還沒刪原本的就斷線，使用者又在網頁清空資源回收筒。這時候原本那封是最後一份
    [Fact]
    public async Task CopyDisappearedBeforeDeleting_KeepsTheOriginal()
    {
        var mail = Deliver("INBOX", "a");
        Want(true, mail);
        var broken = _mailbox.Connect();
        broken.DropBefore("Delete");
        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(broken));
        _mailbox.RemoveMail(Trash, _saved.LocationOf(mail).Uid);

        await ResumeAsync();

        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.DoesNotContain(_mailbox.Calls.Where(c => c.StartsWith("2 ", StringComparison.Ordinal)), c => c.Contains(" Delete ", StringComparison.Ordinal));
    }

    // 某一封一直讓主機斷線的話，不能每一輪都卡在這裡，從此收不到新通知
    [Fact]
    public async Task KeepsFailing_GivesUpAfterFiveTries()
    {
        var mail = Deliver("INBOX", "a");
        Want(true, mail);
        for (var i = 0; i < MailMover.MaxTries; i++)
        {
            var broken = _mailbox.Connect();
            broken.DropBefore("Copy");
            await Assert.ThrowsAsync<IOException>(() => ResumeAsync(broken));
        }

        var last = _mailbox.Connect();
        last.DropBefore("Copy");
        await ResumeAsync(last);

        Assert.Equal(["試了 5 次還不行，1 封信不搬了"], _log);
        Assert.Equal(["a"], _mailbox.MailsIn("INBOX"));
        Assert.Empty(_saved.Moves);

        // 使用者再刪一次就重新算
        await MoveAsync(true, mail);
        Assert.Equal(["a"], _mailbox.MailsIn(Trash));
    }

    [Fact]
    public async Task OtherMailsMarkedDeleted_GetTheirMarksBack_AfterBeingCutOff()
    {
        var (mail, marked) = (Deliver("INBOX", "a"), Deliver("INBOX", "marked", isSeen: true));
        _mailbox.SetFlags("INBOX", marked.Uid, isDeleted: true);
        Want(true, mail);
        var broken = _mailbox.Connect();
        broken.DropAfter("Delete");

        await Assert.ThrowsAsync<IOException>(() => ResumeAsync(broken));

        // 假主機這時候記號還在，真的主機可能已經拿掉了
        _mailbox.SetFlags("INBOX", marked.Uid);
        Assert.NotNull(_saved.Cleared);
        await ResumeAsync();

        Assert.Empty(_mailbox.MailsIn("INBOX"));
        Assert.Null(_saved.Cleared);
        Assert.Equal(["a"], _mailbox.MailsIn(Trash));
    }

    [Fact]
    public async Task ManyMails_MoveInBatches()
    {
        TrackedMail[] mails = [.. Enumerable.Range(1, 120).Select(n => Deliver("INBOX", $"mail-{n}", isSeen: true))];

        await MoveAsync(true, mails);

        Assert.Equal(120, _mailbox.MailsIn(Trash).Count);
        Assert.Empty(_mailbox.MailsIn("INBOX"));
        Assert.Equal([50, 50, 20], _mailbox.Calls.Where(c => c.StartsWith("1 Copy ", StringComparison.Ordinal)).Select(c => c.Split(' ')[3].Split(',').Length));
    }

    // 上一批做完才斷線，下次只做剩下的
    [Fact]
    public async Task CutOffInTheSecondBatch_KeepsTheFirst()
    {
        TrackedMail[] mails = [.. Enumerable.Range(1, 60).Select(n => Deliver("INBOX", $"mail-{n}", isSeen: true))];
        Want(true, mails);
        var broken = _mailbox.Connect();
        var saves = 0;
        await Assert.ThrowsAsync<IOException>(async () => await new MailMover(broken, checkpoint =>
        {
            Save(checkpoint);
            if (checkpoint.Moves.Count(m => m.IsDone) == 50 && saves++ == 0) broken.DropBefore("Copy");
        }, _log.Add).ResumeAsync(_saved, Ct));
        Assert.Equal(50, _mailbox.MailsIn(Trash).Count);

        await ResumeAsync();

        Assert.Equal(60, _mailbox.MailsIn(Trash).Distinct().Count());
        Assert.Equal(60, _mailbox.MailsIn(Trash).Count);
    }
}
