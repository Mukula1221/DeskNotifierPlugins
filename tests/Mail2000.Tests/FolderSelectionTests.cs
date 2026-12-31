using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public sealed class FolderSelectionTests
{
    private static MailFolder F(string full, string name, string? parent, FolderRole role = FolderRole.Normal, bool canOpen = true) =>
        new(full, name, parent, role, canOpen);

    private static MailFolder Inbox() => F("INBOX", "INBOX", null, FolderRole.Inbox);

    private static string[] WatchedNames(IReadOnlyList<MailFolder> all, params string[] skipped) =>
        FolderSelection.Watched(all, skipped).Select(f => f.FullName).ToArray();

    [Fact]
    public void SystemFolders_AreFoundBySpecialUse()
    {
        var all = new[]
        {
            Inbox(),
            F("a", "a", null, FolderRole.Trash), F("b", "b", null, FolderRole.Junk),
            F("c", "c", null, FolderRole.Sent), F("d", "d", null, FolderRole.Drafts),
            F("x", "x", null),
        };
        Assert.Equal(["INBOX", "x"], WatchedNames(all));
    }

    [Fact]
    public void SystemFolders_AreFoundByName_WhenThereIsNoSpecialUse()
    {
        var names = new[] { "資源回收筒", "回收筒", "垃圾郵件", "廣告信匣", "寄件備份", "寄件備份匣", "草稿夾", "草稿匣", "TRASH", "sent items", "Deleted Items", "Junk", "Spam", "Sent", "Drafts" };
        var all = new List<MailFolder> { Inbox(), F("mine", "mine", null) };
        all.AddRange(names.Select(n => F(n, n, null)));
        Assert.Equal(["INBOX", "mine"], WatchedNames(all));
    }

    // 真的主機叫「回收筒」，網頁上寫「資源回收筒」
    [Fact]
    public void Trash_IsTheMarkedOne_ThenTheOneWithTheName()
    {
        Assert.Equal("b", FolderSelection.Trash([Inbox(), F("資源回收筒", "資源回收筒", null), F("b", "b", null, FolderRole.Trash)])?.FullName);
        Assert.Equal("回收筒", FolderSelection.Trash([Inbox(), F("Trash", "Trash", null), F("回收筒", "回收筒", null)])?.FullName);
        Assert.Equal("INBOX.Trash", FolderSelection.Trash([Inbox(), F("INBOX.Trash", "Trash", "INBOX")])?.FullName);

        // 使用者自己建的「專案/Trash」不是，打不開的也不能用
        Assert.Null(FolderSelection.Trash([Inbox(), F("專案", "專案", null), F("專案/Trash", "Trash", "專案"), F("c", "c", null, FolderRole.Trash, canOpen: false)]));
    }

    [Fact]
    public void SystemFolders_UnderTheInbox_AreFoundByName()
    {
        var all = new[]
        {
            Inbox(),
            F("INBOX.Trash", "Trash", "INBOX"),
            F("INBOX.專案", "專案", "INBOX"),
        };
        Assert.Equal(["INBOX", "INBOX.專案"], WatchedNames(all));
        Assert.Equal(["INBOX.專案"], FolderSelection.Choices(all).Select(c => c.Value).ToArray());
    }

    [Fact]
    public void AUserFolderNamedSent_DeeperDown_IsWatched()
    {
        var all = new[]
        {
            Inbox(),
            F("專案", "專案", null),
            F("專案/Sent", "Sent", "專案"),
        };
        Assert.Equal(["INBOX", "專案", "專案/Sent"], WatchedNames(all));
    }

    [Fact]
    public void SubfoldersOfSystemFolders_AreNotWatched()
    {
        var all = new[]
        {
            Inbox(),
            F("Trash", "Trash", null),
            F("Trash/舊的", "舊的", "Trash"),
            F("Trash/舊的/更舊", "更舊", "Trash/舊的"),
            F("x", "x", null, FolderRole.Sent),
            F("x/y", "y", "x"),
        };
        Assert.Equal(["INBOX"], WatchedNames(all));
        Assert.Empty(FolderSelection.Choices(all));
    }

    [Fact]
    public void SkippedFolder_AndEverythingUnderIt_AreNotWatched()
    {
        var all = new[]
        {
            Inbox(),
            F("電子報", "電子報", null),
            F("電子報/廠商B", "廠商B", "電子報"),
            F("電子報/廠商B/2026", "2026", "電子報/廠商B"),
            F("專案", "專案", null),
        };
        Assert.Equal(["INBOX", "專案"], WatchedNames(all, "電子報"));
    }

    [Fact]
    public void Inbox_IsAlwaysWatched_EvenWhenSkipped()
    {
        var all = new[] { Inbox(), F("INBOX.專案", "專案", "INBOX") };
        Assert.Equal(["INBOX", "INBOX.專案"], WatchedNames(all, "INBOX"));
    }

    [Fact]
    public void FoldersThatCannotOpen_AreNotWatched_ButAreChoices()
    {
        var all = new[]
        {
            Inbox(),
            F("專案", "專案", null, canOpen: false),
            F("專案/客戶A", "客戶A", "專案"),
        };
        Assert.Equal(["INBOX", "專案/客戶A"], WatchedNames(all));
        Assert.Equal(["專案", "專案/客戶A"], FolderSelection.Choices(all).Select(c => c.Value).ToArray());
    }

    [Fact]
    public void Choices_AreATree_WithoutInboxAndSystemFolders()
    {
        var all = new[]
        {
            Inbox(),
            F("INBOX.專案", "專案", "INBOX"),
            F("INBOX.Trash", "Trash", "INBOX"),
            F("電子報", "電子報", null),
            F("INBOX.專案.客戶A", "客戶A", "INBOX.專案"),
            F("電子報.廠商B", "廠商B", "電子報"),
            F("INBOX.專案.客戶A.2026", "2026", "INBOX.專案.客戶A"),
        };
        var choices = FolderSelection.Choices(all);
        Assert.Equal(
            ["INBOX.專案", "INBOX.專案.客戶A", "INBOX.專案.客戶A.2026", "電子報", "電子報.廠商B"],
            choices.Select(c => c.Value).ToArray());
        Assert.Equal(
            [null, "INBOX.專案", "INBOX.專案.客戶A", null, "電子報"],
            choices.Select(c => c.Parent).ToArray());
        Assert.Equal("客戶A", choices[1].Label);
    }

    [Fact]
    public void DisplayPath_SkipsTheInbox()
    {
        var all = new[]
        {
            Inbox(),
            F("INBOX.專案", "專案", "INBOX"),
            F("INBOX.專案.客戶A", "客戶A", "INBOX.專案"),
            F("電子報", "電子報", null),
        };
        Assert.Equal("專案/客戶A", FolderSelection.DisplayPath(all[2], all));
        Assert.Equal("專案", FolderSelection.DisplayPath(all[1], all));
        Assert.Equal("電子報", FolderSelection.DisplayPath(all[3], all));
        Assert.Equal("收件夾", FolderSelection.DisplayPath(all[0], all));
    }

    [Fact]
    public void BrokenParentChain_AndCycles_DoNotThrowOrLoop()
    {
        var all = new[]
        {
            Inbox(),
            F("孤兒", "孤兒", "不存在"),
            F("a", "a", "b"),
            F("b", "b", "a"),
        };
        Assert.Equal(["INBOX", "孤兒", "a", "b"], WatchedNames(all));
        Assert.Equal(["孤兒", "a", "b"], FolderSelection.Choices(all).Select(c => c.Value).ToArray());
        Assert.Equal("孤兒", FolderSelection.DisplayPath(all[1], all));
        Assert.False(string.IsNullOrEmpty(FolderSelection.DisplayPath(all[2], all)));
    }
}
