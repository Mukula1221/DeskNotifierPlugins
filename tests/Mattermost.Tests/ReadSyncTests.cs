namespace DeskNotifier.Plugins.Mattermost.Tests;

public class ReadSyncTests
{
    private static UnreadEntry Post(string id, long at, string channel = "c1", string root = "") => new(id, channel, root, at);

    private static (string, bool, bool)[] Brief(IReadOnlyList<ReadTarget> targets) => [.. targets.Select(t => (t.Post.PostId, t.IsRead, t.InThread))];

    [Fact]
    public void ManyRead_InOneChannel_GoesUpToTheNewest()
    {
        var targets = ReadSync.Decide([(Post("p1", 1), true), (Post("p3", 3), true), (Post("p2", 2), true)], collapsedThreads: false);

        Assert.Equal([("p3", true, false)], Brief(targets));
        Assert.Empty(targets[0].MarkedUnread);
    }

    // 從最早那則設回未讀，後面的都跟著變未讀。標成未讀的每一則都要放回清單
    [Fact]
    public void AnyUnread_StartsFromTheOldestUnread()
    {
        var targets = ReadSync.Decide([(Post("p1", 1), true), (Post("p3", 3), false), (Post("p2", 2), false)], collapsedThreads: false);

        Assert.Equal([("p2", false, false)], Brief(targets));
        Assert.Equal(["p2", "p3"], targets[0].MarkedUnread.Select(p => p.PostId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SamePostTwice_TheLastOneWins()
    {
        Assert.Equal([("p1", false, false)], Brief(ReadSync.Decide([(Post("p1", 1), true), (Post("p1", 1), false)], collapsedThreads: false)));
        Assert.Equal([("p1", true, false)], Brief(ReadSync.Decide([(Post("p1", 1), false), (Post("p1", 1), true)], collapsedThreads: false)));
    }

    // 開了收合回覆，回覆改的是討論串自己的時間點。沒開的話，回覆就在頻道裡
    [Fact]
    public void CollapsedThreads_RepliesGoToTheirThread()
    {
        (UnreadEntry, bool)[] changes = [(Post("p1", 1), true), (Post("p2", 2, root: "r1"), true), (Post("p3", 3, channel: "c2"), true)];

        Assert.Equal([("p1", true, false), ("p2", true, true), ("p3", true, false)], Brief(ReadSync.Decide(changes, collapsedThreads: true)));
        Assert.Equal([("p2", true, false), ("p3", true, false)], Brief(ReadSync.Decide(changes, collapsedThreads: false)));
    }
}
