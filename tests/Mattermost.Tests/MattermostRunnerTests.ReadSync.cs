using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Events;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;
using ThreadState = DeskNotifier.Plugins.Mattermost.Api.ThreadState;

namespace DeskNotifier.Plugins.Mattermost.Tests;

// 已讀同步：在工具標的已讀、未讀改到 Mattermost
public partial class MattermostRunnerTests
{
    private static readonly string[] Changing = ["ViewChannel", "SetPostUnread", "SetThreadRead", "SetThreadUnread"];

    private static string[] ChangesIn(FakeMattermostApi api) => [.. api.Calls.Where(c => Changing.Contains(c.Split(' ')[0]))];

    private static string[] UnreadIds(Harness run) => [.. Checkpoint.TryParse(run.Context.Checkpoint)!.Unread.Select(u => u.PostId)];

    private static async Task UntilAsync(Func<bool> done)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("等了 10 秒還沒有等到");
            await Task.Delay(20);
        }
    }

    // d1 有 p1、p2、p3 三則，都通知過，Mattermost 那邊還沒看
    private static async Task<Harness> NotifiedThreeAsync(bool syncRead = true)
    {
        var run = new Harness();
        run.Api.Members.Add(new ChannelMember("d1", T, false, ""));
        await run.StartCaughtUpAsync(values: Values(syncRead: syncRead));
        Post[] posts = [PostOf("p1", "d1", T + 1000), PostOf("p2", "d1", T + 2000), PostOf("p3", "d1", T + 3000)];
        run.Api.Posts.AddRange(posts);
        run.Events.Push(Live(posts[0], "D"), Live(posts[1], "D"), Live(posts[2], "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p3"));
        return run;
    }

    [Fact]
    public async Task SyncRead_Off_LeavesMattermostAlone()
    {
        await using var run = await NotifiedThreeAsync(syncRead: false);

        run.Context.AddReadChange(new ReadChange("p2", true));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await run.SettleAsync();

        Assert.Empty(ChangesIn(run.Api));
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetMember ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncRead_MarksTheChannelUpToThatPost_LaterOnesStayUnread()
    {
        await using var run = await NotifiedThreeAsync();

        run.Context.AddReadChange(new ReadChange("p2", true));
        await UntilAsync(() => ChangesIn(run.Api).Length == 2);
        Assert.Equal(["ViewChannel d1", "SetPostUnread p3"], ChangesIn(run.Api));

        // 標成看過之後，主機推來的時間是現在。p3 不能跟著變已讀
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 60_000 }));
        await run.SettleAsync();
        Assert.Equal(["MarkRead p1", "MarkRead p2"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
        Assert.Equal(["p3"], UnreadIds(run));

        // 只用一次：之後在網頁看過，照主機的時間
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 120_000 }));
        await run.Context.WaitForAsync(c => c.Contains("MarkRead p3"));
    }

    // 主機一直沒推「頻道看過了」的話，記著的時間過一分鐘就不算
    [Fact]
    public async Task SyncRead_OwnReadPoint_ExpiresAfterAMinute()
    {
        await using var run = await NotifiedThreeAsync();
        run.Context.AddReadChange(new ReadChange("p2", true));
        await UntilAsync(() => ChangesIn(run.Api).Length == 2);
        await run.SettleAsync();

        run.Time.Advance(TimeSpan.FromMinutes(2));
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 200_000 }));
        await run.Context.WaitForAsync(c => c.Contains("MarkRead p3"));
    }

    [Fact]
    public async Task SyncRead_NewestPost_OnlyViewsTheChannel()
    {
        await using var run = await NotifiedThreeAsync();

        run.Context.AddReadChange(new ReadChange("p3", true));
        await UntilAsync(() => ChangesIn(run.Api).Length > 0);
        await run.SettleAsync();

        Assert.Equal(["ViewChannel d1"], ChangesIn(run.Api));
    }

    [Fact]
    public async Task SyncRead_MattermostAlreadyViewedFurther_DoesNotPullItBack()
    {
        await using var run = await NotifiedThreeAsync();
        run.Api.Members[0] = new ChannelMember("d1", T + 3000, false, "");

        run.Context.AddReadChange(new ReadChange("p2", true));
        await UntilAsync(() => run.Api.Calls.Contains("GetMember d1"));
        await run.SettleAsync();

        Assert.Empty(ChangesIn(run.Api));
    }

    [Fact]
    public async Task SyncUnread_SetsUnreadFromThatPost_AndWatchesItAgain()
    {
        await using var run = await NotifiedThreeAsync();
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 5000 }));
        await run.Context.WaitForAsync(c => c.Contains("MarkRead p3"));
        run.Api.Members[0] = new ChannelMember("d1", T + 5000, false, "");

        run.Context.AddReadChange(new ReadChange("p2", false));
        await UntilAsync(() => ChangesIn(run.Api).Length > 0);
        await run.SettleAsync();

        Assert.Equal(["SetPostUnread p2"], ChangesIn(run.Api));
        Assert.Equal(["p2"], UnreadIds(run));

        // 之後在網頁看過，工具跟著變已讀
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 9000 }));
        await run.SettleAsync();
        Assert.Equal(2, run.Context.Calls.Count(c => c == "MarkRead p2"));
    }

    [Fact]
    public async Task SyncUnread_AlreadyUnreadInMattermost_OnlyWatchesItAgain()
    {
        await using var run = await NotifiedThreeAsync();
        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 5000 }));
        await run.Context.WaitForAsync(c => c.Contains("MarkRead p3"));
        // 在網頁從 p2 設回未讀過了
        run.Api.Members[0] = new ChannelMember("d1", T + 1500, false, "");

        run.Context.AddReadChange(new ReadChange("p2", false));
        await UntilAsync(() => run.Api.Calls.Contains("GetMember d1"));
        await run.SettleAsync();

        Assert.Empty(ChangesIn(run.Api));
        Assert.Equal(["p2"], UnreadIds(run));
    }

    [Fact]
    public async Task SyncRead_CollapsedThreadReply_ChangesOnlyTheThread()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Threads["r1"] = new ThreadState("r1", true, T);
        run.Api.Members.Add(new ChannelMember("d1", T, false, ""));
        await run.StartCaughtUpAsync(values: Values(syncRead: true));
        run.Events.Push(Live(PostOf("p2", "d1", T + 2000, rootId: "r1"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        run.Context.AddReadChange(new ReadChange("p2", true));
        await UntilAsync(() => ChangesIn(run.Api).Length == 1);

        // 在網頁看過那個討論串，又在工具標成未讀
        run.Api.Threads["r1"] = new ThreadState("r1", true, T + 5000);
        run.Context.AddReadChange(new ReadChange("p2", false));
        await UntilAsync(() => ChangesIn(run.Api).Length == 2);

        Assert.Equal([$"SetThreadRead t1 r1 {T + 2000}", "SetThreadUnread t1 r1 p2"], ChangesIn(run.Api));
    }

    [Fact]
    public async Task SyncRead_GoneOrRefused_LogsAndKeepsRunning()
    {
        await using var run = await NotifiedThreeAsync();
        run.Api.Refused.Add("ViewChannel d1");

        run.Context.AddReadChange(new ReadChange("gone", true));
        run.Context.AddReadChange(new ReadChange("p2", true));
        await run.Context.WaitForAsync(c => c.Contains("Log 已讀狀態沒有同步到 Mattermost：訊息 gone 找不到或沒有權限"));
        await run.Context.WaitForAsync(c => c.Contains("Log 已讀狀態沒有同步到 Mattermost：訊息 p2 找不到或沒有權限"));
        await run.SettleAsync();

        Assert.False(run.Running.IsCompleted);
        Assert.Equal(["ViewChannel d1"], ChangesIn(run.Api));
    }

    [Fact]
    public async Task SyncRead_ServerError_LogsAndKeepsRunning()
    {
        await using var run = await NotifiedThreeAsync();
        run.Api.Errors["ViewChannel d1"] = new PluginUnreachableException("主機暫時無法使用（HTTP 502）");

        run.Context.AddReadChange(new ReadChange("p2", true));
        await run.Context.WaitForAsync(c => c.Contains("Log 已讀狀態沒有同步到 Mattermost：主機暫時無法使用（HTTP 502）"));
        await run.SettleAsync();

        Assert.False(run.Running.IsCompleted);
    }

    // 第一條連線不送 Hello，標的已讀拿進佇列之後才讓連線結束，這時已讀變動一定還沒處理
    private static async Task<Harness> ChangeWaitingBeforeHelloAsync()
    {
        var run = new Harness();
        run.Api.Members.Add(new ChannelMember("d1", T, false, ""));
        run.Api.Posts.Add(PostOf("p2", "d1", T + 2000));
        run.Events.OnConnect = n => n == 0 ? [] : [new Hello()];
        run.Start(values: Values(syncRead: true));
        run.Context.AddReadChange(new ReadChange("p2", true));
        await UntilAsync(() => run.Context.ReadChanges.Count == 0);
        return run;
    }

    [Fact]
    public async Task ReadChange_WaitingWhenSignedInAgain_IsAppliedOnceAfterReconnect()
    {
        await using var run = await ChangeWaitingBeforeHelloAsync();

        run.Events.Push(new Unauthorized());
        await UntilAsync(() => ChangesIn(run.Api).Length > 0);
        await run.SettleAsync();

        Assert.Equal(["ViewChannel d1"], ChangesIn(run.Api));
        Assert.Equal(2, run.Api.SignInCount);
    }

    [Fact]
    public async Task ReadChange_WaitingWhenRunStops_IsAppliedByNextRun()
    {
        await using var run = await ChangeWaitingBeforeHelloAsync();
        await run.StopAsync();

        run.Start(values: Values(syncRead: true));
        await UntilAsync(() => ChangesIn(run.Api).Length > 0);
        await run.SettleAsync();

        Assert.Equal(["ViewChannel d1"], ChangesIn(run.Api));
    }

    [Fact]
    public async Task ReadChange_WaitingWhenSyncTurnedOff_IsDropped()
    {
        await using var run = await ChangeWaitingBeforeHelloAsync();
        await run.StopAsync();
        await run.StartCaughtUpAsync(values: Values(syncRead: false));
        await run.StopAsync();

        await run.StartCaughtUpAsync(values: Values(syncRead: true));
        await run.SettleAsync();

        Assert.Empty(ChangesIn(run.Api));
    }
}
