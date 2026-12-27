namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class ProgressTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    private static Progress Sample(int recent = 2, int unread = 1) => new(
        Progress.StampOf("42"), At,
        [.. Enumerable.Range(1, recent).Select(i => $"n{i}")],
        [.. Enumerable.Range(1, unread).Select(i => new Tracked($"note-{i}", "7/mr/12", At.AddMinutes(i), "99"))],
        new Dictionary<string, long> { ["todo"] = 5 });

    [Fact]
    public void RoundTrips()
    {
        var progress = Sample();

        var read = Progress.Parse(progress.Serialize(), "42")!;

        Assert.Equal((progress.User, progress.LastAt), (read.User, read.LastAt));
        Assert.Equal(progress.Recent, read.Recent);
        Assert.Equal(progress.Unread, read.Unread);
        Assert.Equal(5, read.Numbers["todo"]);
    }

    // 換成別人的 token：從頭開始，不會把那個人以前的事全部跳出來
    [Fact]
    public void OfAnotherUser_IsNull() => Assert.Null(Progress.Parse(Sample().Serialize(), "43"));

    // 進度沒有加密，6.3 版 Jira 的使用者編號就是帳號名稱
    [Fact]
    public void User_IsNotWrittenAsIs() => Assert.DoesNotContain("ming.lee", (Sample() with { User = Progress.StampOf("ming.lee") }).Serialize());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("看不懂")]
    [InlineData("[]")]
    [InlineData("""{"v":2}""")]
    [InlineData("""{"v":1,"user":"x"}""")]
    [InlineData("""{"v":1,"user":"\ud800","last":"2026-12-27T02:00:00.0000000+00:00"}""")]
    public void Unreadable_IsNull(string? text) => Assert.Null(Progress.Parse(text, "42"));

    [Fact]
    public void BrokenEntries_AreSkipped()
    {
        var text = """{"v":1,"user":"USER","last":"2026-12-27T02:00:00.0000000+00:00","recent":["a",3],"unread":[{"id":"x"},5,{"id":"y","on":"t","at":"2026-12-27T02:00:00.0000000+00:00"}],"n":{"a":1,"b":"x"}}""".Replace("USER", Progress.StampOf("42"));

        var read = Progress.Parse(text, "42")!;

        Assert.Equal(["a"], read.Recent);
        Assert.Equal("y", Assert.Single(read.Unread).Id);
        Assert.Equal(["a"], read.Numbers.Keys);
    }

    [Fact]
    public void Serialize_KeepsOnlyTheNewest()
    {
        var read = Progress.Parse(Sample(CommonLimits.MaxRecent + 3, CommonLimits.MaxTracked + 3).Serialize(), "42")!;

        Assert.Equal((CommonLimits.MaxRecent, "n4"), (read.Recent.Count, read.Recent[0]));
        Assert.Equal((CommonLimits.MaxTracked, "note-4"), (read.Unread.Count, read.Unread[0].Id));
    }
}
