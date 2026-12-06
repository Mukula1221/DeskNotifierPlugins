namespace DeskNotifier.Plugins.Mattermost.Tests;

public class CheckpointTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("42")]
    [InlineData("{\"v\":9}")]
    [InlineData("{壞掉")]
    [InlineData("{\"v\":1}")]
    [InlineData("{\"v\":1,\"last\":\"12\",\"unread\":[]}")]
    public void TryParse_Unreadable_IsNull(string? text) => Assert.Null(Checkpoint.TryParse(text));

    [Fact]
    public void RoundTrip_KeepsEverything()
    {
        var checkpoint = new Checkpoint(1765100000000, [new UnreadEntry("p1", "c1", "", 10), new UnreadEntry("p2", "c2", "r1", 20)]);

        var parsed = Checkpoint.TryParse(checkpoint.Serialize());

        Assert.NotNull(parsed);
        Assert.Equal(checkpoint.LastPostAt, parsed.LastPostAt);
        Assert.Equal(checkpoint.Unread, parsed.Unread);
    }

    [Fact]
    public void Serialize_UsesTheAgreedFormat() =>
        Assert.Equal("""{"v":1,"last":5,"unread":[{"post":"p1","channel":"c1","root":"r1","at":4}]}""",
            new Checkpoint(5, [new UnreadEntry("p1", "c1", "r1", 4)]).Serialize());

    [Fact]
    public void TryParse_SkipsBrokenEntries()
    {
        var parsed = Checkpoint.TryParse("""{"v":1,"last":5,"unread":[{"post":"p1","channel":"c1","root":"","at":4},{"post":3},"x"]}""");

        Assert.NotNull(parsed);
        Assert.Equal([new UnreadEntry("p1", "c1", "", 4)], parsed.Unread);
    }

    [Fact]
    public void WithUnread_Over100_DropsOldest()
    {
        var checkpoint = new Checkpoint(0, []);
        for (var i = 1; i <= Checkpoint.MaxUnread + 1; i++)
        {
            checkpoint = checkpoint.WithUnread(new UnreadEntry($"p{i}", "c1", "", i));
        }

        Assert.Equal(Checkpoint.MaxUnread, checkpoint.Unread.Count);
        Assert.Equal("p2", checkpoint.Unread[0].PostId);
        Assert.Equal($"p{Checkpoint.MaxUnread + 1}", checkpoint.Unread[^1].PostId);
    }

    [Fact]
    public void WithUnread_SamePostTwice_KeepsOne()
    {
        var checkpoint = new Checkpoint(0, []).WithUnread(new UnreadEntry("p1", "c1", "", 1)).WithUnread(new UnreadEntry("p1", "c1", "", 1));

        Assert.Single(checkpoint.Unread);
    }

    [Fact]
    public void WithoutUnread_RemovesThatPost()
    {
        var checkpoint = new Checkpoint(0, [new UnreadEntry("p1", "c1", "", 1), new UnreadEntry("p2", "c1", "", 2)]);

        Assert.Equal(["p2"], checkpoint.WithoutUnread("p1").Unread.Select(u => u.PostId));
        Assert.Equal(2, checkpoint.WithoutUnread("p9").Unread.Count);
    }

    // checkpoint 存成沒有加密的檔案（IPluginContext.SaveCheckpoint 的說明）
    [Fact]
    public void Serialize_HasNoMessageText()
    {
        var text = new Checkpoint(5, [new UnreadEntry("p1", "c1", "", 4)]).Serialize();

        Assert.DoesNotContain("message", text);
        Assert.Equal(["v", "last", "unread"], System.Text.Json.JsonDocument.Parse(text).RootElement.EnumerateObject().Select(p => p.Name));
    }
}
