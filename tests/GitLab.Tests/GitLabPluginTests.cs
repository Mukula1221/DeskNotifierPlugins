using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.GitLab.Tests;

public class GitLabPluginTests
{
    private readonly Bench _bench = new();

    private FakeGitLab Host => _bench.Host;

    private GitLabPlugin Plugin => new(() => Host, _bench.Time);

    /// <summary>設計「設定欄位」。</summary>
    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new GitLabPlugin().Fields;

        Assert.Equal(
            [
                ("server", "GitLab 網址", FieldKind.Url, ""), ("token", "Token", FieldKind.Secret, ""), ("interval", "多久查一次", FieldKind.Choice, "1"), ("scope", "通知範圍", FieldKind.Choice, "server"),
                ("topics", "要通知的事", FieldKind.MultiChoice, """["review","assigned","mentioned","reviewed","blocked","pipelineFailed","comments","newIssue","newMr","issueState","mrState","other"]"""),
                ("projects", "專案", FieldKind.Choice, "all"), ("onlyProjects", "要通知的專案", FieldKind.MultiChoice, ""), ("exceptProjects", "不通知的專案", FieldKind.MultiChoice, ""),
                ("syncRead", "已讀時把 GitLab 的待辦標成完成", FieldKind.Toggle, ""),
            ],
            fields.Select(f => (f.Key, f.Label, f.Kind, f.Default)));
        Assert.Equal(["照 GitLab 每個專案的通知設定", "只通知我參與的", "所有動態都通知"], fields[3].Choices.Select(c => c.Label));
        Assert.Equal(["Pipeline 成功", "MR 有新的 commit"], fields[4].Choices.Where(c => !fields[4].Default.Contains($"\"{c.Value}\"")).Select(c => c.Label));
        Assert.All(new[] { 0, 1, 2, 3, 5 }, i => Assert.True(fields[i].IsRequired));
        Assert.Equal("照 GitLab 的設定時，你沒參與的 issue 和 MR，要在專案的鈴鐺選 Watch，或在 Custom 勾起來才會通知。選 Disabled 就全部不通知。不想改 GitLab 的話，選「所有動態都通知」。", fields[3].Help);
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new GitLabPlugin().Info;

        Assert.Equal(("gitlab", "GitLab", new Version(0, 16, 0)), (info.Id, info.Name, info.MinimumHostVersion));
        Assert.Equal(ProjectVersion.Of("GitLab"), info.Version);
        PluginContractChecks.CheckDescription(new GitLabPlugin());
    }

    [Fact]
    public async Task ContractChecks()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12, title: "機密標題-不能出現");
        var first = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, first, _bench.Time);
        await run.StartAsync();
        await run.StopAsync();

        _bench.Time.Advance(TimeSpan.FromHours(8));
        Host.Comment(mr, FakeGitLab.Hua, "關機時留的");
        var second = new RecordingContext(_bench.Values, first.Checkpoint);
        run = new PluginRun(Plugin, second, _bench.Time);
        await run.StartAsync();
        Assert.True(Assert.Single(second.Items).IsCatchUp);

        // 第二輪用同一條連線，不重新登入
        Host.Comment(mr, FakeGitLab.Hua, "開著時留的");
        await run.AdvanceUntilAsync(() => second.Items.Count == 2);
        await run.StopAsync();
        Assert.False(second.Items[1].IsCatchUp);
        Assert.Equal(2, Host.Requests.Count(r => r.Path == "/api/v4/user"));

        PluginContractChecks.CheckCalls(first);
        PluginContractChecks.CheckCalls(second);
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeGitLab.Token, "機密標題-不能出現"]);
    }

    [Fact]
    public async Task ContractChecks_WhenTheHostIsSilentOrRefuses()
    {
        Host.IsSilent = true;
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

        Host.IsSilent = false;
        Host.Intercept = r => r.Header("PRIVATE-TOKEN") is { } token ? FakeHost.Reply(System.Net.HttpStatusCode.Unauthorized, $"壞掉的主機把 {token} 寫回來") : null;
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeGitLab.Token]);
        var error = await Assert.ThrowsAsync<PluginSignInException>(() => Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None));
        Assert.Equal("Token 不對或已經過期，請重新輸入", error.Message);
    }

    [Fact]
    public async Task TestConnection_SignsInAndLooksOnce()
    {
        await Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None);

        Assert.Contains(Host.Requests, r => r.Path == "/api/v4/todos");
    }

    [Theory, InlineData("onlyProjects"), InlineData("exceptProjects")]
    public async Task LoadChoices_ListsProjectsUnderTheirGroups(string field)
    {
        Host.AddProject(7, "shop/web", names: "商店 / 網站");
        Host.AddProject(8, "lab/try");

        var choices = await Plugin.LoadChoicesAsync(field, _bench.Values, CancellationToken.None);

        Assert.Equal([("lab", "lab", null), ("lab/try", "try", "lab"), ("shop", "商店", null), ("shop/web", "網站", (string?)"shop")], choices.Select(c => (c.Value, c.Label, c.Parent)));
        await Assert.ThrowsAsync<ArgumentException>(() => Plugin.LoadChoicesAsync("scope", _bench.Values, CancellationToken.None));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task SyncRead_FinishesTheTodo_OnlyWhenTurnedOn(bool isOn)
    {
        _bench.Settings["syncRead"] = isOn ? "true" : "false";
        var web = Host.AddProject(7, "shop/web");
        var context = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, context, _bench.Time);
        await run.StartAsync();
        var (read, unread) = (Host.AddTodo("assigned", Host.AddIssue(web, 34)), Host.AddTodo("assigned", Host.AddIssue(web, 35)));
        await run.AdvanceUntilAsync(() => context.Items.Count == 2);

        context.AddReadChange(new ReadChange("看不懂的編號", true));
        context.AddReadChange(new ReadChange($"todo-{read.Id}", true));
        context.AddReadChange(new ReadChange($"todo-{unread.Id}", true));
        context.AddReadChange(new ReadChange($"todo-{unread.Id}", false));
        var polls = Host.Requests.Count(r => r.Path == "/api/v4/todos");
        await run.AdvanceUntilAsync(() => Host.Requests.Count(r => r.Path == "/api/v4/todos") >= polls + 2);
        await run.StopAsync();

        Assert.Equal(isOn ? [unread.Id] : [read.Id, unread.Id], Host.Todos.Select(t => t.Id));
        Assert.DoesNotContain(context.Calls, c => c.StartsWith("MarkRead", StringComparison.Ordinal) || c.Contains("沒有同步", StringComparison.Ordinal));
        PluginContractChecks.CheckCalls(context);
    }

    // 只有 read_api 的 token 也能收通知，標不了完成時寫 log 就好
    [Fact]
    public async Task SyncRead_WithAReadOnlyToken_OnlyLogs()
    {
        _bench.Settings["syncRead"] = "true";
        var issue = Host.AddIssue(Host.AddProject(7, "shop/web"), 34);
        var context = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, context, _bench.Time);
        await run.StartAsync();
        var todo = Host.AddTodo("assigned", issue);
        await run.AdvanceUntilAsync(() => context.Items.Count == 1);
        Host.Intercept = r => r.Method == "POST" ? FakeHost.Reply(System.Net.HttpStatusCode.Forbidden, """{"error":"insufficient_scope"}""") : null;

        context.AddReadChange(new ReadChange($"todo-{todo.Id}", true));
        await context.WaitForAsync(c => c.Any(x => x.Contains("要勾 api", StringComparison.Ordinal)));
        Host.Comment(issue, FakeGitLab.Hua, "照樣收得到");
        await run.AdvanceUntilAsync(() => context.Items.Count == 2);
        await run.StopAsync();
    }
}
