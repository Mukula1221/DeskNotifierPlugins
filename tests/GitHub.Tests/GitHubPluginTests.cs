using System.Net;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.GitHub.Tests;

public class GitHubPluginTests
{
    private readonly Bench _bench = new();

    private FakeGitHub Host => _bench.Host;

    private GitHubPlugin Plugin => new(() => Host, _bench.Time);

    /// <summary>設計「設定欄位」。</summary>
    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new GitHubPlugin().Fields;

        Assert.Equal(
            [
                ("server", "GitHub 網址", FieldKind.Url, "https://github.com"), ("token", "Token", FieldKind.Secret, ""), ("interval", "多久查一次", FieldKind.Choice, "1"), ("scope", "通知範圍", FieldKind.Choice, "server"),
                ("topics", "要通知的事", FieldKind.MultiChoice, """["review","assigned","mentioned","teamMentioned","reviewed","comments","newIssue","newPr","issueState","prState","releases","discussions","actionsFailed","security","other"]"""),
                ("projects", "Repo", FieldKind.Choice, "all"), ("onlyProjects", "要通知的 repo", FieldKind.MultiChoice, ""), ("exceptProjects", "不通知的 repo", FieldKind.MultiChoice, ""),
                ("syncRead", "已讀狀態同步到 GitHub", FieldKind.Toggle, ""),
            ],
            fields.Select(f => (f.Key, f.Label, f.Kind, f.Default)));
        Assert.Equal(["照 GitHub 每個 repo 的 Watch 設定", "只通知我參與的"], fields[3].Choices.Select(c => c.Label));
        Assert.Equal(["PR 有新的 commit", "Actions 成功、取消"], fields[4].Choices.Where(c => !fields[4].Default.Contains($"\"{c.Value}\"")).Select(c => c.Label));
        Assert.Equal(Bench.EveryTopic, fields[4].Choices.Select(c => c.Value));
        Assert.Equal("要到 GitHub 的 Settings → Notifications 選「On GitHub」才收得到。沒有 Watch 的 repo，只會通知你參與的。", fields[3].Help);
        Assert.Equal("Actions 的結果要 Watch 那個 repo，再到 GitHub 的 Settings → Notifications → Actions 選「On GitHub」。要收成功的，取消同一個選單的「Only notify for failed workflows」。", fields[4].Help);
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new GitHubPlugin().Info;

        Assert.Equal(("github", "GitHub", new Version(0, 16, 0)), (info.Id, info.Name, info.MinimumHostVersion));
        Assert.Equal(ProjectVersion.Of("GitHub"), info.Version);
        PluginContractChecks.CheckDescription(new GitHubPlugin());
    }

    [Fact]
    public async Task ContractChecks()
    {
        var pr = Host.AddPullRequest(12, title: "機密標題-不能出現");
        var first = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, first, _bench.Time);
        await run.StartAsync();
        await run.StopAsync();

        _bench.Time.Advance(TimeSpan.FromHours(8));
        Host.Comment(pr, "octocat", "關機時留的");
        var second = new RecordingContext(_bench.Values, first.Checkpoint);
        run = new PluginRun(Plugin, second, _bench.Time);
        await run.StartAsync();
        Assert.True(Assert.Single(second.Items).IsCatchUp);

        // 第二輪用同一條連線，不重新問我是誰
        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(pr, "octocat", "開著時留的");
        await run.AdvanceUntilAsync(() => second.Items.Count == 2);
        await run.StopAsync();
        Assert.False(second.Items[1].IsCatchUp);
        Assert.Equal(2, Host.Requests.Count(r => r.Path == "/user"));

        PluginContractChecks.CheckCalls(first);
        PluginContractChecks.CheckCalls(second);
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeGitHub.Token, "機密標題-不能出現"]);
    }

    [Fact]
    public async Task ContractChecks_WhenTheHostIsSilentOrRefuses()
    {
        Host.IsSilent = true;
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

        Host.IsSilent = false;
        Host.Intercept = r => FakeHost.Reply(HttpStatusCode.Unauthorized, $"壞掉的主機把 {r.Header("Authorization")} 寫回來");
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeGitHub.Token]);
        var error = await Assert.ThrowsAsync<PluginSignInException>(() => Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None));
        Assert.Equal("Token 不對或已經過期，請重新輸入", error.Message);
    }

    [Fact]
    public async Task LoadChoices_ListsReposUnderTheirOwners()
    {
        Host.WatchedRepos.AddRange(["shop/web", "lab/try", "shop/api"]);

        var choices = await Plugin.LoadChoicesAsync("exceptProjects", _bench.Values, CancellationToken.None);

        Assert.Equal([("lab", "lab", null), ("lab/try", "try", "lab"), ("shop", "shop", null), ("shop/api", "api", "shop"), ("shop/web", "web", (string?)"shop")], choices.Select(c => (c.Value, c.Label, c.Parent)));
        await Assert.ThrowsAsync<ArgumentException>(() => Plugin.LoadChoicesAsync("scope", _bench.Values, CancellationToken.None));
    }

    // GitHub 一個 PR 只有一筆，全部看過才標，不然還沒看的也會被當成讀過
    [Theory, InlineData(true), InlineData(false)]
    public async Task SyncRead_MarksThePullRequest_WhenEverythingOfItIsRead(bool isOn)
    {
        _bench.Settings["syncRead"] = isOn ? "true" : "false";
        var pr = Host.AddPullRequest(12);
        var context = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, context, _bench.Time);
        await run.StartAsync();
        Host.Comment(pr, "octocat", "一");
        Host.Comment(pr, "octocat", "二");
        await run.AdvanceUntilAsync(() => context.Items.Count == 2);
        var polls = 0;
        async Task TwoMorePollsAsync()
        {
            polls = Host.Requests.Count(r => r.Path == "/notifications");
            await run.AdvanceUntilAsync(() => Host.Requests.Count(r => r.Path == "/notifications") >= polls + 2);
        }

        context.AddReadChange(new ReadChange("看不懂的編號", true));
        context.AddReadChange(new ReadChange(context.Items[0].Id, true));
        await TwoMorePollsAsync();
        Assert.True(Host.Threads[0].IsUnread);

        context.AddReadChange(new ReadChange(context.Items[1].Id, true));
        await TwoMorePollsAsync();
        await run.StopAsync();

        Assert.Equal(!isOn, Host.Threads[0].IsUnread);
        Assert.DoesNotContain(context.Calls, c => c.StartsWith("MarkRead", StringComparison.Ordinal) || c.Contains("沒有同步", StringComparison.Ordinal));
        PluginContractChecks.CheckCalls(context);
    }

    // GitHub 只能整個 PR 一起標。剛好有新留言時標下去，那則留言就不會再通知
    [Fact]
    public async Task SyncRead_WhenSomethingNewJustHappened_KeepsItUnread()
    {
        _bench.Settings["syncRead"] = "true";
        var pr = Host.AddPullRequest(12);
        var context = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, context, _bench.Time);
        await run.StartAsync();
        Host.Comment(pr, "octocat", "一");
        await run.AdvanceUntilAsync(() => context.Items.Count == 1);

        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(pr, "octocat", "二");
        context.AddReadChange(new ReadChange(context.Items[0].Id, true));
        await run.AdvanceUntilAsync(() => context.Items.Count == 2);
        Assert.True(Host.Threads[0].IsUnread);

        context.AddReadChange(new ReadChange(context.Items[1].Id, true));
        await run.AdvanceUntilAsync(() => !Host.Threads[0].IsUnread);
        await run.StopAsync();
    }

    [Fact]
    public async Task SyncRead_MarkedUnreadAgain_IsNotCountedAsRead()
    {
        _bench.Settings["syncRead"] = "true";
        var pr = Host.AddPullRequest(12);
        var context = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, context, _bench.Time);
        await run.StartAsync();
        Host.Comment(pr, "octocat", "一");
        Host.Comment(pr, "octocat", "二");
        await run.AdvanceUntilAsync(() => context.Items.Count == 2);

        foreach (var (index, isRead) in new[] { (0, true), (0, false), (1, true) }) context.AddReadChange(new ReadChange(context.Items[index].Id, isRead));
        var polls = Host.Requests.Count(r => r.Path == "/notifications");
        await run.AdvanceUntilAsync(() => Host.Requests.Count(r => r.Path == "/notifications") >= polls + 2);
        await run.StopAsync();

        Assert.True(Host.Threads[0].IsUnread);
    }
}
