using System.Net;
using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Jira.Tests;

public class JiraApiTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);

    private static JiraSignIn SignInFor(FakeJira host) => host.Flavor == Flavor.Cloud
        ? new JiraSignIn(SignInKind.Cloud, host.Email, FakeJira.AccessToken)
        : new JiraSignIn(SignInKind.Password, "ming.lee", FakeJira.Password);

    private Task<IJiraApi> ConnectAsync(FakeJira host, string address = "https://jira.example.com", JiraSignIn? signIn = null) =>
        JiraConnection.ConnectAsync(new Uri(address), signIn ?? SignInFor(host), host, _time, CancellationToken.None);

    [Theory]
    [InlineData(Flavor.Old, "https://jira.example.com/browse/SHOP-123", "6.3.15", false)]
    [InlineData(Flavor.New, "https://jira.example.com/secure/Dashboard.jspa", "10.3.26", false)]
    [InlineData(Flavor.Cloud, "https://jira.example.com/jira/software/projects/SHOP/boards/1", "1001.0.0-SNAPSHOT", true)]
    public async Task Connect_FindsJira_AndKnowsWhichKind(Flavor flavor, string address, string version, bool isCloud)
    {
        var host = new FakeJira(_time, flavor);
        using var api = await ConnectAsync(host, address);

        Assert.Equal((FakeJira.Address, version, isCloud), (api.Server, api.Version, api is CloudJiraApi));
        Assert.All(host.Requests, r => Assert.Null(r.Header("Authorization")));
    }

    [Fact]
    public async Task Connect_OtherSite_SaysItIsNotJira()
    {
        var host = new FakeJira(_time, Flavor.New) { Intercept = _ => FakeHost.Reply(HttpStatusCode.OK, """{"status":"OK"}""") };

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", (await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync(host))).Message);
    }

    // 有的公司不讓沒登入的人看版本，還是要連得上
    [Fact]
    public async Task Connect_WhenTheVersionIsHidden_TakesItAsSelfHosted()
    {
        var host = new FakeJira(_time, Flavor.Old) { HidesVersion = true };
        using var api = await ConnectAsync(host);

        Assert.Equal(("", true), (api.Version, api is ServerJiraApi));
        Assert.Equal("李小明", (await api.GetMeAsync(CancellationToken.None)).DisplayName);
    }

    [Theory]
    [InlineData(Flavor.Old, "Token", "這台 Jira 是 6.3 版，沒有 Token，登入方式請改選「帳號密碼」")]
    [InlineData(Flavor.Old, "Cloud", "這台是自己架的 Jira，登入方式請改選「帳號密碼」")]
    [InlineData(Flavor.New, "Cloud", "這台是自己架的 Jira，登入方式請改選「帳號密碼」或「Token」")]
    [InlineData(Flavor.Cloud, "Password", "這是雲端版的 Jira，登入方式請改選「雲端版」")]
    [InlineData(Flavor.Cloud, "Token", "這是雲端版的 Jira，登入方式請改選「雲端版」")]
    public async Task Connect_WithTheWrongWayToSignIn_SaysWhichToChoose(Flavor flavor, string kind, string expected)
    {
        var host = new FakeJira(_time, flavor);

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => ConnectAsync(host, signIn: new JiraSignIn(Enum.Parse<SignInKind>(kind), "ming.lee", FakeJira.Password)));

        Assert.Equal(expected, error.Message);

        // 密碼不能送出去
        Assert.All(host.Requests, r => Assert.Null(r.Header("Authorization")));
    }

    [Fact]
    public async Task Token_SignsIn_FromVersion814()
    {
        using var api = await ConnectAsync(new FakeJira(_time, Flavor.New) { Version = "8.14.0" }, signIn: new JiraSignIn(SignInKind.Token, "", FakeJira.AccessToken));

        Assert.Equal(new JiraUser("JIRAUSER10100", "ming.lee", "李小明"), await api.GetMeAsync(CancellationToken.None));
        await Assert.ThrowsAsync<PluginSignInException>(() => ConnectAsync(new FakeJira(_time, Flavor.New) { Version = "8.13.27" }, signIn: new JiraSignIn(SignInKind.Token, "", FakeJira.AccessToken)));
    }

    // Jira 11 預設停用帳號密碼。說成密碼錯誤的話，使用者只會一直改密碼
    [Fact]
    public async Task PasswordsTurnedOff_SaysToChooseToken()
    {
        var host = new FakeJira(_time, Flavor.New) { Version = "11.3.15", RefusesPasswords = true };
        using var withPassword = await ConnectAsync(host);

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => withPassword.GetMeAsync(CancellationToken.None));

        Assert.Equal("這台 Jira 停用了帳號密碼，登入方式請改選「Token」", error.Message);
        using var withToken = await ConnectAsync(host, signIn: new JiraSignIn(SignInKind.Token, "", FakeJira.AccessToken));
        Assert.Equal("李小明", (await withToken.GetMeAsync(CancellationToken.None)).DisplayName);
    }

    // 執行到一半才停用，例如公司升級到 Jira 11。當成那張單看不到就會一直跳過，什麼都不說
    [Fact]
    public async Task PasswordsTurnedOffLater_StopsTheRound()
    {
        var host = new FakeJira(_time, Flavor.New);
        host.AddIssue("SHOP-1", assignee: host.Me);
        using var api = await ConnectAsync(host);
        host.RefusesPasswords = true;

        await Assert.ThrowsAsync<PluginSignInException>(() => api.FindUpdatedAsync("updated >= -5m AND assignee = currentUser()", 100, CancellationToken.None));
        await Assert.ThrowsAsync<PluginSignInException>(() => api.GetIssueAsync(host.Issues[0].Id, CancellationToken.None));
    }

    /// <param name="sent">送出幾次。錯太多次會被要求輸入驗證碼，所以不能重試。雲端版有兩個入口，各送一次。</param>
    [Theory]
    [InlineData(Flavor.Old, "Password", 1, "帳號或密碼錯誤")]
    [InlineData(Flavor.New, "Token", 1, "Token 不對或已經過期，請重新輸入")]
    [InlineData(Flavor.Cloud, "Cloud", 2, "Email 或 API token 不對，或 API token 已經過期")]
    public async Task WrongSecret_IsNotRetried_AndExplained(Flavor flavor, string kind, int sent, string expected)
    {
        var host = new FakeJira(_time, flavor);
        using var api = await ConnectAsync(host, signIn: new JiraSignIn(Enum.Parse<SignInKind>(kind), "ming.lee", "wrong-secret"));

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal(expected, error.Message);
        var hosts = host.Requests.Where(r => r.Header("Authorization") is not null).Select(r => r.Address.Host).ToList();
        Assert.Equal(sent, hosts.Count);
        Assert.Distinct(hosts);
        Assert.DoesNotContain("wrong-secret", error.ToString());
    }

    [Fact]
    public async Task CloudToken_WithScopes_GoesThroughAtlassian()
    {
        var host = new FakeJira(_time, Flavor.Cloud) { Scopes = ["read:jira-work", "read:jira-user"] };
        var issue = host.AddIssue("SHOP-1", assignee: host.Me);
        using var api = await ConnectAsync(host);

        Assert.Equal("李小明", (await api.GetMeAsync(CancellationToken.None)).DisplayName);
        host.ForgetRequests();
        Assert.NotNull(await api.FindUpdatedAsync("updated >= -5m AND assignee = currentUser()", 100, CancellationToken.None));
        Assert.NotNull(await api.GetIssueAsync(issue.Id, CancellationToken.None));
        Assert.Single(await api.GetProjectsAsync(CancellationToken.None));

        Assert.All(host.Requests, r => Assert.StartsWith($"https://api.atlassian.com/ex/jira/{FakeJira.CloudId}/rest/api/2/", r.Address.AbsoluteUri));

        // 「打開網頁」要開使用者看得到的網站
        Assert.Equal("https://jira.example.com/browse/SHOP-1", api.AddressOf("SHOP-1", null).AbsoluteUri);
    }

    [Fact]
    public async Task CloudToken_WithoutScopes_StaysOnTheSite()
    {
        var host = new FakeJira(_time, Flavor.Cloud);
        using var api = await ConnectAsync(host);

        await api.GetMeAsync(CancellationToken.None);
        await api.GetProjectsAsync(CancellationToken.None);

        Assert.All(host.Requests, r => Assert.Equal("jira.example.com", r.Address.Host));
    }

    [Theory, InlineData("read:jira-work"), InlineData("read:jira-user")]
    public async Task CloudToken_MissingAScope_SaysWhichToTick(string missing)
    {
        var host = new FakeJira(_time, Flavor.Cloud) { Scopes = [.. new[] { "read:jira-work", "read:jira-user" }.Where(s => s != missing)] };
        using var api = await ConnectAsync(host);

        var error = await Assert.ThrowsAsync<PluginSignInException>(async () =>
        {
            await api.GetMeAsync(CancellationToken.None);
            await api.FindUpdatedAsync("updated >= -5m AND assignee = currentUser()", 1, CancellationToken.None);
        });

        Assert.Equal("這把 API token 的權限不夠，要勾 read:jira-work 和 read:jira-user", error.Message);
    }

    [Fact]
    public async Task TooManyFailures_AsksToSignInWithABrowserFirst()
    {
        var host = new FakeJira(_time, Flavor.Old);
        using var api = await ConnectAsync(host, signIn: new JiraSignIn(SignInKind.Password, "ming.lee", "wrong-secret"));
        for (var i = 0; i < 2; i++) await Assert.ThrowsAsync<PluginSignInException>(() => api.GetMeAsync(CancellationToken.None));

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal("登入失敗太多次，先用瀏覽器登入一次 Jira，再回來重新輸入密碼", error.Message);
    }

    /// <summary>三種格式讀出一樣的資料，之後的規則才能只有一份。</summary>
    [Theory, InlineData(Flavor.Old), InlineData(Flavor.New), InlineData(Flavor.Cloud)]
    public async Task Issue_ReadsTheSame_FromEveryKind(Flavor flavor)
    {
        var host = new FakeJira(_time, flavor);
        var issue = host.AddIssue("SHOP-123", assignee: host.Me, iWatch: true);
        host.Move(issue, host.Hua, "進行中");
        _time.Advance(TimeSpan.FromMinutes(1));
        host.Assign(issue, host.Hua, host.Hua);
        host.Comment(issue, host.Hua, $"{host.MentionOf(host.Me)} 看一下", "<p>李小明 看一下</p>");
        using var api = await ConnectAsync(host);
        var me = await api.GetMeAsync(CancellationToken.None);

        var read = (await api.GetIssueAsync(issue.Id, CancellationToken.None))!;

        Assert.Equal((issue.Id, "SHOP-123", "按鈕按不下去", "SHOP", true, issue.CreatedAt), (read.Id, read.Key, read.Summary, read.ProjectKey, read.IsWatching, read.CreatedAt));
        Assert.Equal((host.Hua.Key, "王小華"), (read.Assignee!.Id, read.Assignee.DisplayName));
        Assert.Equal(["status", "assignee"], read.Changes.Select(c => c.Fields[0].Field));
        Assert.Equal(new FieldChange("status", "1", "待辦", "2", "進行中"), read.Changes[0].Fields[0]);
        Assert.Equal((host.Me.Key, host.Hua.Key), (read.Changes[1].Fields[0].From, read.Changes[1].Fields[0].To));
        var comment = Assert.Single(read.Comments);
        Assert.Equal(("王小華", "<p>李小明 看一下</p>", Start.AddMinutes(1)), (comment.Author!.DisplayName, comment.Html, comment.At));
        Assert.Contains(api.MentionOf(me), comment.Body);
    }

    [Theory, InlineData(Flavor.Old), InlineData(Flavor.Cloud)]
    public async Task FindUpdated_ReadsEveryPage_UpToALimit(Flavor flavor)
    {
        var host = new FakeJira(_time, flavor);
        for (var i = 1; i <= 230; i++)
        {
            host.AddIssue($"SHOP-{i}", assignee: host.Me).UpdatedAt = Start.AddSeconds(i);
        }

        using var api = await ConnectAsync(host);

        var all = await api.FindUpdatedAsync("updated >= -5m AND assignee = currentUser()", 1000, CancellationToken.None);
        Assert.Equal((230, "SHOP-230", "SHOP-1"), (all!.Count, all[0].Key, all[^1].Key));
        Assert.Equal(Start.AddSeconds(230), all[0].UpdatedAt);
        Assert.Equal(200, (await api.FindUpdatedAsync("updated >= -5m AND assignee = currentUser()", 200, CancellationToken.None))!.Count);
    }

    [Fact]
    public async Task FindUpdated_QueryJiraDoesNotUnderstand_IsNull()
    {
        var host = new FakeJira(_time, Flavor.Old) { IsWatchingOff = true };
        using var api = await ConnectAsync(host);

        Assert.Null(await api.FindUpdatedAsync("updated >= -5m AND watcher = currentUser()", 100, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Issue_ThatCannotBeRead_IsNull(HttpStatusCode status)
    {
        var host = new FakeJira(_time, Flavor.Old);
        host.AddIssue("SHOP-1").Answers = status;
        using var api = await ConnectAsync(host);

        Assert.Null(await api.GetIssueAsync(host.Issues[0].Id, CancellationToken.None));
    }

    [Fact]
    public async Task Issue_TooLargeToRead_IsNull()
    {
        var host = new FakeJira(_time, Flavor.Old);
        host.AddIssue("SHOP-1").IsHuge = true;
        using var api = await ConnectAsync(host);

        Assert.Null(await api.GetIssueAsync(host.Issues[0].Id, CancellationToken.None));
    }

    [Theory]
    [InlineData(502, "主機暫時無法使用（HTTP 502）")]
    [InlineData(429, "查詢次數太多，晚一點會自動再試")]
    [InlineData(302, "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址")]
    public async Task HostProblems_StopTheRound(int status, string expected)
    {
        var host = new FakeJira(_time, Flavor.Old);
        host.AddIssue("SHOP-1");
        using var api = await ConnectAsync(host);
        host.Intercept = _ => FakeHost.Reply((HttpStatusCode)status);

        Assert.Equal(expected, (await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetIssueAsync(host.Issues[0].Id, CancellationToken.None))).Message);
        Assert.Equal(expected, (await Assert.ThrowsAsync<PluginUnreachableException>(() => api.FindUpdatedAsync("x", 1, CancellationToken.None))).Message);
    }

    [Theory, InlineData(Flavor.Old), InlineData(Flavor.Cloud)]
    public async Task Projects_AreListed(Flavor flavor)
    {
        var host = new FakeJira(_time, flavor);
        for (var i = 0; i < 60; i++) host.AddIssue($"P{i}-1");
        using var api = await ConnectAsync(host);

        var projects = await api.GetProjectsAsync(CancellationToken.None);

        Assert.Equal((60, new JiraProject("P0", "P0 專案")), (projects.Count, projects[0]));
    }

    [Theory]
    [InlineData(Flavor.Old, "/browse/SHOP-1?focusedCommentId=55&page=com.atlassian.jira.plugin.system.issuetabpanels:comment-tabpanel#comment-55", "[~ming.lee]", "ming.lee")]
    [InlineData(Flavor.Cloud, "/browse/SHOP-1?focusedCommentId=55", "[~accountid:5b10a2844c20165700ede21g]", "5b10a2844c20165700ede21g")]
    public async Task AddressesAndMentions_DifferByKind(Flavor flavor, string address, string mention, string word)
    {
        using var api = await ConnectAsync(new FakeJira(_time, flavor));
        var me = await api.GetMeAsync(CancellationToken.None);

        Assert.Equal((address, mention, word), (api.AddressOf("SHOP-1", "55").PathAndQuery + api.AddressOf("SHOP-1", "55").Fragment, api.MentionOf(me), api.SearchWord(me)));
        Assert.Equal("https://jira.example.com/browse/SHOP-1", api.AddressOf("SHOP-1", null).AbsoluteUri);
    }
}
