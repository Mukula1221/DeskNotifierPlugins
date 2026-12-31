using System.Net.WebSockets;
using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Events;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;
using ThreadState = DeskNotifier.Plugins.Mattermost.Api.ThreadState;

namespace DeskNotifier.Plugins.Mattermost.Tests;

public partial class MattermostRunnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
    private static readonly long T = Now.ToUnixTimeMilliseconds();
    private static readonly long Day = (long)TimeSpan.FromDays(1).TotalMilliseconds;

    private static FieldValues Values(string quietChannels = "[]", bool threads = true, string? oldChannels = null, string? notify = null, bool syncRead = false)
    {
        var stored = new Dictionary<string, string>
        {
            ["server"] = "https://chat.example.com", ["account"] = "ming", ["threads"] = threads ? "true" : "false", ["quietChannels"] = quietChannels,
        };
        if (oldChannels is not null) stored["channels"] = oldChannels;
        if (notify is not null) stored["notify"] = notify;
        if (syncRead) stored["syncRead"] = "true";
        return new FieldValues(stored, key => key == "password" ? FakeMattermostApi.Password : null);
    }

    private static Channel Chan(string id, string type = "O", long lastPostAt = 0) =>
        new(id, type is "D" or "G" ? "" : "t1", type, id, type is "D" or "G" ? "" : "測試環境", lastPostAt);

    private static Post PostOf(string id, string channelId, long at, string message = "hello", string userId = "u2", string rootId = "") =>
        new(id, channelId, rootId, userId, message, "", at, false, false, false, "", [], []);

    private static Posted Live(Post post, string channelType = "O", string[]? mentions = null, string[]? followers = null, string sender = "@hua") =>
        new(post, channelType, channelType is "D" or "G" ? "" : "t1", channelType == "D" ? sender : "測試環境", mentions ?? [], followers ?? [], sender);

    private static string CheckpointAt(long last, params UnreadEntry[] unread) => new Checkpoint(last, unread).Serialize();

    // 第一次和補漏

    [Fact]
    public async Task FirstRun_SendsNothingOld_SavesNewestPostTime_ThenCatchUpFinished()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Channels.Add(Chan("c2", "O", T - 5000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));

        await run.StartCaughtUpAsync();

        // 起點用頻道清單裡最新一則的伺服器時間，不用本機時間 T
        Assert.Equal(["LoadCheckpoint", "ReportConnected", $"SaveCheckpoint {CheckpointAt(T - 1000)}", "CatchUpFinished"], run.Context.Calls);
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetPosts"));
    }

    [Fact]
    public async Task FirstRun_NoChannels_UsesLocalTime()
    {
        await using var run = new Harness();

        await run.StartCaughtUpAsync();

        Assert.Equal(CheckpointAt(T), run.Context.Checkpoint);
    }

    // 補漏時查到比頻道清單新的訊息，別的頻道同時間的訊息可能還在佇列裡。處理佇列中斷時，checkpoint 不能已經超過那一則
    [Fact]
    public async Task CatchUp_PostNewerThanChannelList_CheckpointDoesNotPassQueuedPosts()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("a", "D", T - 5000));
        run.Api.Channels.Add(Chan("b", "D", T - 90_000));
        // P_A 在查完頻道清單之後才發，所以清單裡 a 的最後一則還是 T-5000；P_B 只在佇列裡
        run.Api.Posts.Add(PostOf("pa", "a", T - 1000));
        run.Api.Posts.Add(PostOf("pb", "b", T - 3000));
        run.Events.Fail(new WebSocketException("主機關閉了連線"));
        run.Events.Push(Live(PostOf("pb", "b", T - 3000), "D"));

        run.Start(CheckpointAt(T - 60_000));

        await Assert.ThrowsAsync<PluginUnreachableException>(() => run.Running);
        Assert.Equal(["pa"], run.Context.Items.Select(i => i.Id));
        Assert.True(Checkpoint.TryParse(run.Context.Checkpoint)!.LastPostAt < T - 3000);
    }

    [Fact]
    public async Task CatchUp_PostNewerThanChannelList_CheckpointAdvancesWhenQueueReachesIt()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("a", "D", T - 5000));
        run.Api.Posts.Add(PostOf("pa", "a", T - 1000));
        run.Events.OnConnect = _ => [new Hello(), Live(PostOf("pa", "a", T - 1000), "D")];

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));
        await run.Context.WaitForAsync(c => c.Any(x => x.StartsWith("SaveCheckpoint") && x.Contains($"\"last\":{T - 1000}")));

        Assert.Single(run.Context.Items, i => i.Id == "pa");
        Assert.Equal(T - 1000, Checkpoint.TryParse(run.Context.Checkpoint)!.LastPostAt);
    }

    [Fact]
    public async Task CatchUp_MissedDirect_PublishedAsCatchUp()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Members.Add(new ChannelMember("d1", T - 120_000, false, ""));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        var item = Assert.Single(run.Context.Items);
        Assert.Equal("p1", item.Id);
        Assert.True(item.IsCatchUp);
        Assert.Equal(TimeSpan.Zero, item.HoldFor);
        Assert.Equal("華 陳 私訊你", item.Title);
        Assert.Equal(new Uri("https://chat.example.com/team-a/pl/p1"), item.OpenUri);
        Assert.Equal(CheckpointAt(T - 1000, new UnreadEntry("p1", "d1", "", T - 1000)), run.Context.Checkpoint);
        PluginContractChecks.CheckCalls(run.Context);
    }

    [Fact]
    public async Task CatchUp_AlreadyViewedInBrowser_Skipped()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Members.Add(new ChannelMember("d1", T - 1000, false, ""));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Empty(run.Context.Items);
        Assert.Equal(CheckpointAt(T - 1000), run.Context.Checkpoint);
    }

    [Fact]
    public async Task CatchUp_ThreadReply_UsesThreadReadState()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("c1", "O", T - 1000));
        run.Api.Members.Add(new ChannelMember("c1", T, false, ""));
        run.Api.Posts.Add(PostOf("p1", "c1", T - 2000, rootId: "r1"));
        run.Api.Posts.Add(PostOf("p2", "c1", T - 1000, rootId: "r2"));
        run.Api.Threads["r1"] = new ThreadState("r1", true, T - 5000);
        run.Api.Threads["r2"] = new ThreadState("r2", true, T - 500);

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        // 頻道看過了，但只有 r2 的討論串看過
        var item = Assert.Single(run.Context.Items);
        Assert.Equal("p1", item.Id);
        Assert.Equal("華 陳 在 測試環境 回覆討論串", item.Title);
    }

    [Fact]
    public async Task CatchUp_SameThreadTwice_AsksServerOnce()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("c1", "O", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "c1", T - 2000, rootId: "r1"));
        run.Api.Posts.Add(PostOf("p2", "c1", T - 1000, rootId: "r1"));
        run.Api.Threads["r1"] = new ThreadState("r1", true, 0);

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal(["p1", "p2"], run.Context.Items.Select(i => i.Id));
        Assert.Single(run.Api.Calls, c => c == "GetThread t1 r1");
    }

    [Fact]
    public async Task CatchUp_CheckpointFortyDaysOld_OnlyLast30Days()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 10 * Day));
        run.Api.Posts.Add(PostOf("old", "d1", T - 35 * Day));
        run.Api.Posts.Add(PostOf("new", "d1", T - 10 * Day));

        await run.StartCaughtUpAsync(CheckpointAt(T - 40 * Day));

        Assert.Contains($"GetPosts d1 {T - 30 * Day}", run.Api.Calls);
        Assert.Equal(["new"], run.Context.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task CatchUp_UnreadableCheckpoint_TreatedAsFirstRun()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));

        await run.StartCaughtUpAsync("{壞掉");

        Assert.Empty(run.Context.Items);
        Assert.Equal(CheckpointAt(T - 1000), run.Context.Checkpoint);
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetPosts"));
    }

    [Fact]
    public async Task CatchUp_OnlyQueriesChannelsWithNewPosts()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c1", "O", T - 1000));
        run.Api.Channels.Add(Chan("c2", "O", T - 90_000));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal([$"GetPosts c1 {T - 60_000}"], run.Api.Calls.Where(c => c.StartsWith("GetPosts")));
    }

    [Fact]
    public async Task CatchUp_SeveralChannels_PublishedOldestFirst()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Channels.Add(Chan("d2", "D", T - 2000));
        run.Api.Posts.Add(PostOf("p3", "d1", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 3000));
        run.Api.Posts.Add(PostOf("p2", "d2", T - 2000));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal(["p1", "p2", "p3"], run.Context.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task CatchUp_MissingSender_SaysSomeone()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000, userId: "u404"));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal("有人 私訊你", Assert.Single(run.Context.Items).Title);
    }

    [Fact]
    public async Task CatchUp_NoTeams_OpenUriIsTheServer()
    {
        await using var run = new Harness();
        run.Api.Teams.Clear();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal(run.Api.Server, Assert.Single(run.Context.Items).OpenUri);
    }

    // 筆記第 3 題：收合回覆關著時，主機可能沒記追蹤者，改看自己有沒有發過第一則或回覆過
    [Fact]
    public async Task CatchUp_NoFollowRecord_CollapsedOff_UsesParticipation()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c1", "O", T - 1000));
        run.Api.Posts.Add(PostOf("r1", "c1", T - 90_000, userId: "me"));
        run.Api.Posts.Add(PostOf("p1", "c1", T - 2000, rootId: "r1"));
        run.Api.Posts.Add(PostOf("r2", "c1", T - 90_000, userId: "u3"));
        run.Api.Posts.Add(PostOf("p2", "c1", T - 1000, rootId: "r2"));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Equal(["p1"], run.Context.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task CatchUp_NoFollowRecord_CollapsedOn_IsNotFollowing()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("c1", "O", T - 1000));
        run.Api.Posts.Add(PostOf("r1", "c1", T - 90_000, userId: "me"));
        run.Api.Posts.Add(PostOf("p1", "c1", T - 2000, rootId: "r1"));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Empty(run.Context.Items);
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetThreadPosts"));
    }

    [Fact]
    public async Task CatchUp_DirectThread_AsksWithFirstTeam()
    {
        await using var run = new Harness();
        run.Api.Teams.Add(new Team("t2", "team-b"));
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000, rootId: "r1", message: "回覆"));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));

        Assert.Contains("GetThread t1 r1", run.Api.Calls);
    }

    // 即時和重複

    [Fact]
    public async Task Live_Direct_PublishedWithHold()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Any(x => x.StartsWith("SaveCheckpoint") && x.Contains("p1")));

        var item = Assert.Single(run.Context.Items);
        Assert.False(item.IsCatchUp);
        Assert.Equal(TimeSpan.FromSeconds(3), item.HoldFor);
        Assert.Equal("華 陳 私訊你", item.Title);
        Assert.Equal(CheckpointAt(T + 1000, new UnreadEntry("p1", "d1", "", T + 1000)), run.Context.Checkpoint);
        PluginContractChecks.CheckCalls(run.Context);
    }

    [Fact]
    public async Task Live_PostAlsoFoundByCatchUp_PublishedOnce()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 1000));
        run.Api.Posts.Add(PostOf("p1", "d1", T - 1000));
        // 連上之後、補漏之前收到的事件
        run.Events.OnConnect = _ => [new Hello(), Live(PostOf("p1", "d1", T - 1000), "D")];

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000));
        await run.SettleAsync();

        Assert.Single(run.Context.Items, i => i.Id == "p1");
        PluginContractChecks.CheckCalls(run.Context);
    }

    // 這則訊息讓整次執行失敗的話，重新連線補漏又會碰到同一則，主程式試幾次就把插件停掉，從此收不到通知
    [Fact]
    public async Task Live_MessageThatCannotBeConverted_IsNotifiedWithoutContent_AndTheRunGoesOn()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000, message: null!), "D"));
        run.Events.Push(Live(PostOf("p2", "d1", T + 2000), "D"));
        await run.Context.WaitForAsync(c => c.Count(x => x.StartsWith("Publish")) == 2);

        var item = run.Context.Items[0];
        Assert.Equal("p1", item.Id);
        Assert.Equal("華 陳 私訊你", item.Title);
        Assert.Equal("傳了一則訊息", item.Body);
        Assert.Null(item.Content);
        Assert.Contains(run.Context.Calls, c => c.StartsWith("Log") && c.Contains("p1"));
    }

    [Fact]
    public async Task Live_IgnoredMessage_StillAdvancesCheckpoint()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync(values: Values(quietChannels: """["c1"]"""));

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, "大家早")));
        await run.Context.WaitForAsync(c => c.Contains($"SaveCheckpoint {CheckpointAt(T + 1000)}"));

        Assert.Empty(run.Context.Items);
    }

    [Fact]
    public async Task Live_NotifyMentionsOnly_ChannelMessageIsSkipped()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync(values: Values(notify: "mention"));

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, "大家早")));
        run.Events.Push(Live(PostOf("p2", "c1", T + 2000, "@ming 請看一下"), mentions: ["me"]));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        Assert.Equal(["p2"], run.Context.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Live_MentionDisagreesWithServer_Logs()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, "@ming 請看機密報告"), mentions: []));
        run.Events.Push(Live(PostOf("p2", "c1", T + 2000, "@ming 請看"), mentions: ["me"]));
        await run.SettleAsync();

        var logs = run.Context.Calls.Where(c => c.StartsWith("Log")).ToList();
        Assert.Equal(["Log 提到你的判斷和主機不同：p1"], logs);
    }

    // 私訊的 mentions 一定有自己，比了只會一直報不同（筆記第 4 題）
    [Fact]
    public async Task Live_DirectMessage_DoesNotCompareMentions()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D", mentions: ["me"]));
        await run.SettleAsync();

        Assert.DoesNotContain(run.Context.Calls, c => c.StartsWith("Log"));
    }

    [Fact]
    public async Task Live_MissingSender_UsesSenderNameFromEvent()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000, userId: "u404"), "D", sender: "@lin"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal("lin 私訊你", Assert.Single(run.Context.Items).Title);
    }

    // 只有查不到這個人才用備用名稱。斷網時寄件人會變成「有人」留在清單裡，要停下來讓主程式重試
    [Fact]
    public async Task Live_SenderLookupFails_ThrowsInsteadOfFallback()
    {
        await using var run = new Harness();
        run.Api.Errors["GetUser u2"] = new PluginUnreachableException("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。");
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));

        // 沒丟例外的話執行不會結束，限時才不會卡住
        await Assert.ThrowsAsync<PluginUnreachableException>(() => run.Running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Empty(run.Context.Items);
    }

    [Fact]
    public async Task Live_SenderLookedUpOncePerRun()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"), Live(PostOf("p2", "d1", T + 2000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        Assert.Single(run.Api.Calls, c => c == "GetUser u2");
    }

    // 筆記第 1 題：頻道成員達 1000 人時 @channel 不算
    [Fact]
    public async Task Live_ChannelWideMention_LargeChannelIgnored()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("big"));
        run.Api.Channels.Add(Chan("small"));
        run.Api.MemberCounts["big"] = 1000;
        run.Api.MemberCounts["small"] = 999;
        await run.StartCaughtUpAsync(values: Values(quietChannels: """["big","small"]"""));

        run.Events.Push(
            Live(PostOf("p1", "big", T + 1000, "@channel 開會")),
            Live(PostOf("p2", "small", T + 2000, "@channel 開會")),
            Live(PostOf("p3", "big", T + 3000, "@all 開會")),
            Live(PostOf("p4", "big", T + 4000, "@here @ming 開會")));
        await run.SettleAsync();

        Assert.Equal(["p2", "p4"], run.Context.Items.Select(i => i.Id));
        Assert.Single(run.Api.Calls, c => c == "GetMemberCount big");
        Assert.Single(run.Api.Calls, c => c == "GetMemberCount small");
    }

    [Fact]
    public async Task Live_ThreadReply_FollowersHaveMe_DoesNotAskServer()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, rootId: "r1"), followers: ["me"]));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal("華 陳 在 測試環境 回覆討論串", Assert.Single(run.Context.Items).Title);
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetThread"));
    }

    // followers 沒有自己不代表沒追蹤（筆記第 4 題）
    [Fact]
    public async Task Live_ThreadReply_NoFollowers_AsksServer()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Threads["r1"] = new ThreadState("r1", true, 0);
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, rootId: "r1")), Live(PostOf("p2", "c1", T + 2000, rootId: "r2")));
        await run.SettleAsync();

        Assert.Equal(["p1"], run.Context.Items.Select(i => i.Id));
        Assert.Contains("GetThread t1 r1", run.Api.Calls);
    }

    [Fact]
    public async Task Live_ThreadReply_SettingOff_DoesNotAskServer()
    {
        await using var run = new Harness();
        run.Api.Threads["r1"] = new ThreadState("r1", true, 0);
        await run.StartCaughtUpAsync(values: Values(threads: false));

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, rootId: "r1")));
        await run.SettleAsync();

        Assert.Empty(run.Context.Items);
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetThread"));
    }

    [Fact]
    public async Task Live_MyReply_CountsAsParticipating()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, userId: "me", rootId: "r1")), Live(PostOf("p2", "c1", T + 2000, rootId: "r1")));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetThreadPosts"));
    }

    [Fact]
    public async Task Live_UnreadableEvent_LogsAndKeepsListening()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Push(new UnreadableEvent(), Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Contains("Log 看不懂的事件", run.Context.Calls);
    }

    [Fact]
    public async Task Live_UnquietChannel_RootPostPublished()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c9"));
        await run.StartCaughtUpAsync();

        run.Events.Push(Live(PostOf("p1", "c9", T + 1000)));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal("華 陳 在 測試環境", Assert.Single(run.Context.Items).Title);
    }

    [Fact]
    public async Task Live_QuietChannel_RootPostSkipped()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c9"));
        await run.StartCaughtUpAsync(values: Values(quietChannels: """["c9"]"""));

        run.Events.Push(Live(PostOf("p1", "c9", T + 1000)));
        await run.SettleAsync();

        Assert.Empty(run.Context.Items);
    }

    [Fact]
    public async Task OldChannelsValue_IsIgnored()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c9"));
        await run.StartCaughtUpAsync(values: Values(oldChannels: """["c9"]"""));

        run.Events.Push(Live(PostOf("p1", "c9", T + 1000)));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal("華 陳 在 測試環境", Assert.Single(run.Context.Items).Title);
    }

    // 收回

    [Fact]
    public async Task ChannelsViewed_MarksThatChannelsItemsUpToTheTime()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"), Live(PostOf("p2", "d1", T + 3000), "D"), Live(PostOf("p3", "d2", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p3"));

        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 2000 }));
        await run.SettleAsync();

        Assert.Equal(["MarkRead p1"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
        Assert.Equal(["p2", "p3"], Checkpoint.TryParse(run.Context.Checkpoint)!.Unread.Select(u => u.PostId));
    }

    [Fact]
    public async Task ChannelsViewed_CollapsedThreads_KeepsThreadReplies()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"), Live(PostOf("p2", "d1", T + 2000, rootId: "r1"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 5000 }));
        await run.SettleAsync();

        Assert.Equal(["MarkRead p1"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
    }

    [Fact]
    public async Task ChannelsViewed_CollapsedOff_IncludesThreadReplies()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p2", "d1", T + 2000, rootId: "r1"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        run.Events.Push(new ChannelsViewed(new Dictionary<string, long> { ["d1"] = T + 5000 }));
        await run.Context.WaitForAsync(c => c.Contains("MarkRead p2"));
    }

    [Fact]
    public async Task ThreadViewed_MarksThatThreadsItemsUpToTheTime()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(
            Live(PostOf("p1", "d1", T + 1000, rootId: "r1"), "D"),
            Live(PostOf("p2", "d1", T + 3000, rootId: "r1"), "D"),
            Live(PostOf("p3", "d1", T + 1000, rootId: "r2"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p3"));

        run.Events.Push(new ThreadViewed("r1", T + 2000));
        await run.SettleAsync();

        Assert.Equal(["MarkRead p1"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
    }

    [Fact]
    public async Task AllThreadsViewed_ChannelScope_OnlyThatChannelsReplies()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(
            Live(PostOf("p1", "d1", T + 1000, rootId: "r1"), "D"),
            Live(PostOf("p2", "d1", T + 1000), "D"),
            Live(PostOf("p3", "d2", T + 1000, rootId: "r3"), "D"),
            Live(PostOf("p4", "d1", T + 9000, rootId: "r1"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p4"));

        run.Events.Push(new AllThreadsViewed("t1", "d1", T + 5000));
        await run.SettleAsync();

        Assert.Equal(["MarkRead p1"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
    }

    // 主機 MarkAllAsReadByTeam 的條件是 ThreadTeamId = 團隊 OR ThreadTeamId = ''，私訊、群組私訊的討論串也算在內（11.9.1 thread_store.go）
    [Fact]
    public async Task AllThreadsViewed_TeamScopeWithoutTime_ThatTeamsAndDirectReplies()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c1"));
        run.Api.Channels.Add(new Channel("c2", "t2", "O", "c2", "別隊", 0));
        await run.StartCaughtUpAsync();
        run.Events.Push(
            Live(PostOf("p1", "c1", T + 1000, "@ming", rootId: "r1"), mentions: ["me"]),
            Live(PostOf("p2", "c1", T + 9000, "@ming"), mentions: ["me"]),
            Live(PostOf("p3", "c2", T + 1000, "@ming", rootId: "r3"), mentions: ["me"]),
            Live(PostOf("p4", "d1", T + 1000, rootId: "r4"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p4"));

        run.Events.Push(new AllThreadsViewed("t1", "", null));
        await run.SettleAsync();

        Assert.Equal(["MarkRead p1", "MarkRead p4"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
    }

    [Fact]
    public async Task PostDeleted_MarksDeleted_TwiceIsFine()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        run.Events.Push(new PostDeleted("p1", ""), new PostDeleted("p1", ""));
        await run.SettleAsync();

        Assert.Contains("MarkDeleted p1", run.Context.Calls);
        Assert.Empty(Checkpoint.TryParse(run.Context.Checkpoint)!.Unread);
        Assert.False(run.Running.IsCompleted);
    }

    // 沒有識別碼的話，所有不是回覆的通知都會被當成那一則的回覆收回
    [Fact]
    public async Task PostDeleted_WithoutId_ChangesNothing()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        run.Events.Push(new PostDeleted("", ""));
        await run.SettleAsync();

        Assert.DoesNotContain(run.Context.Calls, c => c.StartsWith("MarkDeleted"));
        Assert.Equal("p1", Assert.Single(Checkpoint.TryParse(run.Context.Checkpoint)!.Unread).PostId);
    }

    // 刪掉討論串第一則時，主機只推第一則（筆記第 5 題）
    [Fact]
    public async Task PostDeleted_ThreadRoot_AlsoDeletesItsReplies()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000, rootId: "r1"), "D"), Live(PostOf("p2", "d1", T + 2000, rootId: "r2"), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        run.Events.Push(new PostDeleted("r1", ""), new PostDeleted("p2", "r2"));
        await run.SettleAsync();

        Assert.Equal(["MarkDeleted r1", "MarkDeleted p1", "MarkDeleted p2"], run.Context.Calls.Where(c => c.StartsWith("MarkDeleted")));
        Assert.Empty(Checkpoint.TryParse(run.Context.Checkpoint)!.Unread);
    }

    [Fact]
    public async Task Restart_PreviouslySentAndViewed_MarkedRead()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("d1", "D", T - 90_000));
        run.Api.Members.Add(new ChannelMember("d1", T - 30_000, false, ""));
        run.Api.Members.Add(new ChannelMember("d2", T - 90_000, false, ""));

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000, new UnreadEntry("p1", "d1", "", T - 60_000), new UnreadEntry("p2", "d2", "", T - 60_000)));

        Assert.Equal(["MarkRead p1"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
        Assert.Equal(CheckpointAt(T - 60_000, new UnreadEntry("p2", "d2", "", T - 60_000)), run.Context.Checkpoint);
    }

    [Fact]
    public async Task Restart_CollapsedThreadReply_UsesThreadReadState()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("c1", "O", T - 90_000));
        run.Api.Members.Add(new ChannelMember("c1", T, false, ""));
        run.Api.Threads["r1"] = new ThreadState("r1", true, T - 90_000);
        run.Api.Threads["r2"] = new ThreadState("r2", true, T);

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000, new UnreadEntry("p1", "c1", "r1", T - 60_000), new UnreadEntry("p2", "c1", "r2", T - 60_000)));

        Assert.Equal(["MarkRead p2"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
    }

    // 退出的頻道查不到成員資料，查討論串也可能被拒。留著的話永遠收不回，而且每次重連都卡在同一則
    [Fact]
    public async Task Restart_LeftChannel_MarksReadWithoutAsking()
    {
        await using var run = new Harness();
        run.Api.CollapsedThreads = true;
        run.Api.Channels.Add(Chan("c1", "O", T - 90_000));
        run.Api.Members.Add(new ChannelMember("c1", T - 90_000, false, ""));
        run.Api.Errors["GetThread t1 r1"] = new PluginUnreachableException("主機拒絕了要求（HTTP 403）");

        await run.StartCaughtUpAsync(CheckpointAt(T - 60_000,
            new UnreadEntry("p1", "gone", "r1", T - 60_000), new UnreadEntry("p2", "gone", "", T - 60_000), new UnreadEntry("p3", "c1", "", T - 60_000)));

        Assert.Equal(["MarkRead p1", "MarkRead p2"], run.Context.Calls.Where(c => c.StartsWith("MarkRead")));
        Assert.DoesNotContain(run.Api.Calls, c => c.StartsWith("GetThread"));
        Assert.Equal(CheckpointAt(T - 60_000, new UnreadEntry("p3", "c1", "", T - 60_000)), run.Context.Checkpoint);
    }

    // 登入、token、停止

    [Fact]
    public async Task SignIn_SavesTokenForNextRun()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        Assert.Equal(1, run.Api.SignInCount);
        Assert.Equal(run.Api.Token, run.Tokens.Get(run.Api.Server, "ming"));
        Assert.Equal([run.Api.Token!], run.Events.Tokens);
    }

    [Fact]
    public async Task CachedToken_StillValid_DoesNotSignInAgain()
    {
        await using var run = new Harness();
        run.Tokens.Set(run.Api.Server, "ming", run.Api.IssueToken());

        await run.StartCaughtUpAsync();

        Assert.Equal(0, run.Api.SignInCount);
        Assert.Equal("GetMe", run.Api.Calls[0]);
    }

    [Fact]
    public async Task CachedToken_Expired_SignsInOnce()
    {
        await using var run = new Harness();
        run.Tokens.Set(run.Api.Server, "ming", "tok-secret-old");

        await run.StartCaughtUpAsync();

        Assert.Equal(1, run.Api.SignInCount);
        Assert.NotEqual("tok-secret-old", run.Tokens.Get(run.Api.Server, "ming"));
    }

    [Fact]
    public async Task WrongPassword_ThrowsSignIn_SignsInOnce()
    {
        await using var run = new Harness();
        run.Api.RejectSignIn = true;

        run.Start();

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => run.Running);
        Assert.Equal("帳號或密碼錯誤", ex.Message);
        Assert.Equal(1, run.Api.SignInCount);
    }

    [Fact]
    public async Task Unauthorized_MidRun_ReSignsInOnce_ThenContinues()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Api.ExpireTokens();
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal(2, run.Api.SignInCount);
        Assert.Equal(run.Api.Token, run.Tokens.Get(run.Api.Server, "ming"));
    }

    [Fact]
    public async Task Unauthorized_ReSignInRejected_ThrowsSignIn()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Api.ExpireTokens();
        run.Api.RejectSignIn = true;
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => run.Running);
        Assert.Equal("帳號或密碼錯誤", ex.Message);
        Assert.Equal(2, run.Api.SignInCount);
        Assert.Null(run.Tokens.Get(run.Api.Server, "ming"));
    }

    // 密碼剛剛才登入成功，同一個呼叫再 401 跟密碼無關，丟登入失敗的話主程式會停止重試
    [Fact]
    public async Task Unauthorized_AgainAfterReSignIn_ThrowsUnreachable()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Api.AlwaysUnauthorized.Add("GetThread t1 r1");
        run.Events.Push(Live(PostOf("p1", "c1", T + 1000, rootId: "r1")));

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => run.Running);
        Assert.Equal("主機拒絕了要求（HTTP 401）", ex.Message);
        Assert.Equal(2, run.Api.SignInCount);
        Assert.Equal(2, run.Api.Calls.Count(c => c == "GetThread t1 r1"));
    }

    // 主機撤銷登入時舊連線不斷線、只是不再推事件，重新登入後要用新的 token 重連
    [Fact]
    public async Task Unauthorized_MidRun_ReconnectsWithNewToken()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        var old = run.Api.Token!;

        run.Api.ExpireTokens();
        // 查 p1 的寄件人時才發現 token 失效
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        run.Events.Delivers = token => token != old;
        run.Events.Push(Live(PostOf("p2", "d1", T + 2000), "D"));
        await run.Context.WaitForAsync(c => c.Contains("Publish p2"));

        Assert.Equal([old, run.Api.Token!], run.Events.Tokens);
        Assert.Equal(2, run.Api.SignInCount);
        Assert.Single(run.Context.Items, i => i.Id == "p1");
    }

    [Fact]
    public async Task Idle_FiveMinutesWithoutEvents_ChecksToken()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        await run.SettleAsync();

        run.Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await run.SettleAsync();
        Assert.DoesNotContain("GetMe", run.Api.Calls);

        await run.AdvanceUntilAsync(() => run.Api.Calls.Contains("GetMe"));
    }

    [Fact]
    public async Task Idle_TokenRevoked_SignsInAgainAndReconnects()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        var old = run.Api.Token!;

        run.Api.ExpireTokens();
        run.Events.Delivers = token => token != old;
        run.Events.Push(Live(PostOf("p1", "d1", T + 1000), "D"));
        await run.AdvanceUntilAsync(() => run.Context.Calls.Contains("Publish p1"));

        Assert.Equal([old, run.Api.Token!], run.Events.Tokens);
        Assert.Equal(2, run.Api.SignInCount);
    }

    [Fact]
    public async Task ConnectionRejected_ReSignsInAndReconnects()
    {
        await using var run = new Harness();
        run.Events.OnConnect = n => n == 0 ? [new Unauthorized()] : [new Hello()];

        await run.StartCaughtUpAsync();

        Assert.Equal(2, run.Api.SignInCount);
        Assert.Equal(2, run.Events.Tokens.Count);
        Assert.NotEqual(run.Events.Tokens[0], run.Events.Tokens[1]);
    }

    // 密碼剛剛才登入成功，連線還被拒跟密碼無關，和 REST 再 401 一樣不能讓主程式以為密碼錯了
    [Fact]
    public async Task ConnectionRejectedTwice_ThrowsUnreachable()
    {
        await using var run = new Harness();
        run.Events.OnConnect = _ => [new Unauthorized()];

        run.Start();

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => run.Running);
        Assert.Equal("主機拒絕了要求（HTTP 401）", ex.Message);
        Assert.Equal(2, run.Api.SignInCount);
    }

    [Fact]
    public async Task ConnectionRejected_ReSignInRejected_ThrowsSignIn()
    {
        await using var run = new Harness();
        run.Tokens.Set(run.Api.Server, "ming", run.Api.IssueToken());
        run.Api.RejectSignIn = true;
        run.Events.OnConnect = _ => [new Unauthorized()];

        run.Start();

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => run.Running);
        Assert.Equal("帳號或密碼錯誤", ex.Message);
        Assert.Equal(1, run.Api.SignInCount);
    }

    [Fact]
    public async Task Disconnect_ThrowsUnreachable_KeepsToken()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Fail(new WebSocketException("主機關閉了連線"));

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => run.Running);
        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", ex.Message);
        Assert.IsType<WebSocketException>(ex.InnerException);
        Assert.NotNull(run.Tokens.Get(run.Api.Server, "ming"));
        Assert.DoesNotContain("SignOut", run.Api.Calls);
    }

    [Fact]
    public async Task UnknownStreamError_IsNotHiddenAsUnreachable()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        run.Events.Fail(new InvalidOperationException("bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.Running);
    }

    [Fact]
    public async Task Cancel_SignsOutAndForgetsToken()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();

        await run.StopAsync();

        Assert.Equal("SignOut", run.Api.Calls[^1]);
        Assert.Null(run.Api.Token);
        Assert.Null(run.Tokens.Get(run.Api.Server, "ming"));
    }

    [Fact]
    public async Task Cancel_SignOutFails_StillStopsAndLogs()
    {
        await using var run = new Harness();
        run.Api.SignOutError = new PluginUnreachableException("連不到主機");
        await run.StartCaughtUpAsync();

        await run.StopAsync();

        Assert.Contains("Log 登出沒有成功：PluginUnreachableException", run.Context.Calls);
        Assert.Null(run.Tokens.Get(run.Api.Server, "ming"));
    }

    [Fact]
    public async Task SettingsChanged_ReloadsMentionSettings()
    {
        await using var run = new Harness();
        run.Api.Channels.Add(Chan("c1"));
        await run.StartCaughtUpAsync();

        run.Api.Me = run.Api.Me with { Mentions = new MentionSettings(["部署"], false, true) };
        run.Events.Push(new SettingsChanged(null), Live(PostOf("p1", "c1", T + 1000, "部署好了"), mentions: ["me"]));
        await run.Context.WaitForAsync(c => c.Contains("Publish p1"));

        Assert.Equal("華 陳 在 測試環境 提到你", Assert.Single(run.Context.Items).Title);
    }

    [Fact]
    public async Task SettingsChanged_SomeoneElse_DoesNotReload()
    {
        await using var run = new Harness();
        await run.StartCaughtUpAsync();
        var before = run.Api.Calls.Count(c => c == "GetMembers");

        run.Events.Push(new SettingsChanged("u2"));
        await run.SettleAsync();

        Assert.Equal(before, run.Api.Calls.Count(c => c == "GetMembers"));
        Assert.DoesNotContain("GetMe", run.Api.Calls);
    }

    [Fact]
    public void TokenCache_KeyIsServerAndAccount_AccountIsCaseSensitive()
    {
        var cache = new TokenCache();
        var server = new Uri("https://chat.example.com/");
        cache.Set(server, "ming", "t1");

        Assert.Equal("t1", cache.Get(new Uri("https://CHAT.example.com/"), "ming"));
        Assert.Null(cache.Get(server, "Ming"));
        Assert.Null(cache.Get(new Uri("https://other.example.com/"), "ming"));

        cache.Remove(server, "ming", "t1");
        Assert.Null(cache.Get(server, "ming"));
    }

    // 上一次執行停不下來被放棄，晚一步登出時，不能清掉新的這一次登入拿到的
    [Fact]
    public void TokenCache_Remove_OnlyThatToken()
    {
        var cache = new TokenCache();
        var server = new Uri("https://chat.example.com/");
        cache.Set(server, "ming", "t1");
        cache.Set(server, "ming", "t2");

        cache.Remove(server, "ming", "t1");
        Assert.Equal("t2", cache.Get(server, "ming"));

        cache.Remove(server, "ming", "t2");
        Assert.Null(cache.Get(server, "ming"));
    }

    [Fact]
    public async Task TokenCache_SafeFromManyThreads()
    {
        var cache = new TokenCache();
        var server = new Uri("https://chat.example.com/");

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() =>
        {
            cache.Set(server, $"user{i}", $"t{i}");
            _ = cache.Get(server, $"user{(i + 1) % 50}");
            if (i % 2 == 0) cache.Remove(server, $"user{i}", $"t{i}");
        })));

        Assert.Equal("t1", cache.Get(server, "user1"));
        Assert.Null(cache.Get(server, "user2"));
    }

    /// <summary>一次執行的假主機、假事件和收結果的 context。</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private CancellationTokenSource _stop = new();
        private int _sentinel;

        public Harness() => Api.Users["u2"] = new User("u2", "hua", "華", "陳", "");

        public FakeMattermostApi Api { get; } = new();

        public FakeEventStream Events { get; } = new();

        public TokenCache Tokens { get; } = new();

        // 和 MattermostPlugin 一樣跨執行沿用
        public UnsyncedReadChanges Unsynced { get; } = new();

        public FakeTimeProvider Time { get; } = new(Now);

        public RecordingContext Context { get; private set; } = null!;

        public Task Running { get; private set; } = Task.CompletedTask;

        public void Start(string? checkpoint = null, FieldValues? values = null)
        {
            // StopAsync 之後再 Start 是下一次執行
            if (_stop.IsCancellationRequested)
            {
                _stop.Dispose();
                _stop = new();
            }

            Context = new RecordingContext(values ?? Values(), checkpoint);
            var runner = new MattermostRunner(Api, Events, Tokens, Time, Unsynced);
            Running = Task.Run(() => runner.RunAsync(Context, _stop.Token));
        }

        public async Task StartCaughtUpAsync(string? checkpoint = null, FieldValues? values = null)
        {
            Start(checkpoint, values);
            // 執行先失敗的話，直接看到那個例外，不要等 10 秒逾時
            var first = await Task.WhenAny(Running, Context.WaitForAsync(c => c.Contains("CatchUpFinished")));
            if (Running.IsCompleted) await Running;
            await first;
        }

        // 推一則自己發的訊息，等它的 checkpoint 存好，前面推的事件就都處理完了
        public async Task SettleAsync()
        {
            var at = T + 1_000_000 + ++_sentinel;
            Events.Push(Live(PostOf($"sentinel{_sentinel}", "c1", at, userId: "me")));
            await Context.WaitForAsync(c => c.Any(x => x.StartsWith("SaveCheckpoint") && x.Contains($"\"last\":{at}")));
        }

        // runner 可能還沒開始計時，所以每次推 5 分鐘、等一下再看，直到條件成立
        public async Task AdvanceUntilAsync(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
            {
                Time.Advance(TimeSpan.FromMinutes(5));
                await Task.Delay(20);
            }

            Assert.True(done());
        }

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Running);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await Record.ExceptionAsync(() => Running);
            _stop.Dispose();
        }
    }
}
