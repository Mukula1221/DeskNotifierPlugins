using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.Jira.Tests;

public class JiraPluginTests
{
    private readonly Bench _bench = new();

    private FakeJira Host => _bench.Host;

    private JiraPlugin Plugin => new(() => Host, _bench.Time);

    /// <summary>設計「設定欄位」和「登入方式」。</summary>
    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new JiraPlugin().Fields;

        Assert.Equal(
            [
                ("server", "Jira 網址", FieldKind.Url, ""), ("signIn", "登入方式", FieldKind.Choice, "password"), ("account", "帳號", FieldKind.Text, ""), ("password", "密碼", FieldKind.Secret, ""),
                ("token", "Token", FieldKind.Secret, ""), ("email", "Email", FieldKind.Text, ""), ("apiToken", "API token", FieldKind.Secret, ""), ("interval", "多久查一次", FieldKind.Choice, "1"),
                ("roles", "哪些單", FieldKind.MultiChoice, """["assignee","reporter","watcher"]"""), ("topics", "要通知的事", FieldKind.MultiChoice, """["assigned","mentioned","comments","status","priority"]"""),
                ("projects", "專案", FieldKind.Choice, "all"), ("onlyProjects", "要通知的專案", FieldKind.MultiChoice, ""), ("exceptProjects", "不通知的專案", FieldKind.MultiChoice, ""),
            ],
            fields.Select(f => (f.Key, f.Label, f.Kind, f.Default)));
        Assert.Equal(["account", "email"], fields.Where(f => f.IsIdentity).Select(f => f.Key));
        Assert.Equal(["改指派給別人", "修復版本、Sprint 改變", "標題、描述改變", "新的附件", "其他欄位改變"], fields[9].Choices.Where(c => !fields[9].Default.Contains($"\"{c.Value}\"")).Select(c => c.Label));
    }

    [Theory]
    [InlineData("password", "account,password")]
    [InlineData("token", "token")]
    [InlineData("cloud", "email,apiToken")]
    public void SignInFields_FollowTheChosenWay(string signIn, string expected)
    {
        var shown = new JiraPlugin().Fields.Where(f => f.VisibleWhen?.Key == "signIn" && f.IsVisible(new Dictionary<string, string> { ["signIn"] = signIn }));

        Assert.Equal(expected, string.Join(",", shown.Select(f => f.Key)));
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new JiraPlugin().Info;

        Assert.Equal(("jira", "Jira", new Version(0, 16, 0)), (info.Id, info.Name, info.MinimumHostVersion));
        Assert.Equal(ProjectVersion.Of("Jira"), info.Version);
        PluginContractChecks.CheckDescription(new JiraPlugin());
    }

    [Fact]
    public async Task ContractChecks()
    {
        var issue = Host.AddIssue("SHOP-1", summary: "機密標題-不能出現", assignee: Host.Me);
        var first = new RecordingContext(_bench.Values);
        var run = new PluginRun(Plugin, first, _bench.Time);
        await run.StartAsync();
        await run.StopAsync();

        _bench.Time.Advance(TimeSpan.FromHours(8));
        Host.Comment(issue, Host.Hua, "關機時留的");
        var second = new RecordingContext(_bench.Values, first.Checkpoint);
        run = new PluginRun(Plugin, second, _bench.Time);
        await run.StartAsync();
        Assert.True(Assert.Single(second.Items).IsCatchUp);

        // 第二輪用同一條連線，不重新登入
        Host.Comment(issue, Host.Hua, "開著時留的");
        await run.AdvanceUntilAsync(() => second.Items.Count == 2);
        await run.StopAsync();
        Assert.False(second.Items[1].IsCatchUp);
        Assert.Equal(2, Host.Requests.Count(r => r.Path == "/rest/api/2/myself"));

        PluginContractChecks.CheckCalls(first);
        PluginContractChecks.CheckCalls(second);
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeJira.Password, "機密標題-不能出現"]);
    }

    [Fact]
    public async Task ContractChecks_WhenTheHostIsSilentOrRefuses()
    {
        Host.IsSilent = true;
        await PluginContractChecks.CheckStopsQuicklyAsync(Plugin, _bench.Values, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

        Host.IsSilent = false;
        var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"ming.lee:{FakeJira.Password}"));
        Host.Intercept = r => r.Header("Authorization") is { } given ? FakeHost.Reply(System.Net.HttpStatusCode.Unauthorized, $"壞掉的主機把 {given} 寫回來") : null;
        await PluginContractChecks.CheckNeverLogsSecretsAsync(Plugin, _bench.Values, [FakeJira.Password, basic]);

        // 密碼錯一次就停，不能讓帳號被鎖住
        Host.ForgetRequests();
        var error = await Assert.ThrowsAsync<PluginSignInException>(() => Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None));
        Assert.Equal("帳號或密碼錯誤", error.Message);
        Assert.Single(Host.Requests, r => r.Header("Authorization") is not null);
    }

    // 按「測試連線」就要發現查不了，不要等到之後才收不到通知
    [Fact]
    public async Task TestConnection_SignsInAndSearchesOnce()
    {
        await Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None);

        Assert.Contains(Host.Requests, r => r.Path == "/rest/api/2/search");
    }

    [Theory, InlineData(Flavor.Old), InlineData(Flavor.Cloud)]
    public async Task LoadChoices_ListsProjects(Flavor flavor)
    {
        var bench = new Bench(flavor);
        bench.Host.AddIssue("SHOP-1");
        bench.Host.AddIssue("LAB-1");
        var plugin = new JiraPlugin(() => bench.Host, bench.Time);

        var choices = await plugin.LoadChoicesAsync("onlyProjects", bench.Values, CancellationToken.None);

        Assert.Equal([("LAB", "LAB 專案（LAB）"), ("SHOP", "SHOP 專案（SHOP）")], choices.Select(c => (c.Value, c.Label)));
        await Assert.ThrowsAsync<ArgumentException>(() => plugin.LoadChoicesAsync("roles", bench.Values, CancellationToken.None));
    }
}
