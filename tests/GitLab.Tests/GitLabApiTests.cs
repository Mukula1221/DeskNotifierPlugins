using System.Net;
using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitLab.Tests;

public class GitLabApiTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeGitLab _host;

    public GitLabApiTests() => _host = new FakeGitLab(_time);

    private Task<IGitLabApi> ConnectAsync(string address = "https://gitlab.example.com", string token = FakeGitLab.Token) =>
        GitLabApi.ConnectAsync(new Uri(address), token, _host, _time, CancellationToken.None);

    [Fact]
    public async Task Connect_FromTheAddressOfAMergeRequest_FindsTheServer()
    {
        using var api = await ConnectAsync("https://gitlab.example.com/shop/web/-/merge_requests/12");

        Assert.Equal(FakeGitLab.Address, api.Server);

        // 找位置的時候還不知道是不是 GitLab，不能把 token 送出去
        Assert.All(_host.Requests, r => Assert.Null(r.Header("PRIVATE-TOKEN")));
    }

    [Fact]
    public async Task Connect_OtherSite_SaysItIsNotGitLab()
    {
        _host.Intercept = _ => FakeHost.Reply(HttpStatusCode.NotFound, "<html>", "text/html");

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", (await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync())).Message);
    }

    [Theory]
    [InlineData(401, """{"message":"401 Unauthorized"}""", true, "Token 不對或已經過期，請重新輸入")]
    [InlineData(403, """{"error":"insufficient_scope","error_description":"The request requires higher privileges","scope":"api read_api"}""", true, "這把 token 的權限不夠，要勾 read_api")]
    [InlineData(403, """{"error":"insufficient_granular_scope","error_description":"lacks the required permissions: [Todo: Read]. body-secret"}""", true, "這把 token 少了權限：Todo: Read。到 GitLab 的 Personal access tokens 補上")]
    [InlineData(403, """{"message":"403 Forbidden - body-secret"}""", false, "GitLab 不讓這個帳號查詢，請先用瀏覽器登入看看")]
    [InlineData(400, "body-secret", false, "GitLab 拒絕了要求（HTTP 400）")]
    [InlineData(502, "body-secret", false, "主機暫時無法使用（HTTP 502）")]
    public async Task Problems_AreExplained_WithoutTheBody(int status, string body, bool isSignIn, string expected)
    {
        using var api = await ConnectAsync();
        _host.Intercept = r => r.Path == "/api/v4/todos" ? FakeHost.Reply((HttpStatusCode)status, body) : null;

        var error = await Assert.ThrowsAnyAsync<Exception>(() => api.GetPendingTodosAsync(CancellationToken.None));

        Assert.Equal((isSignIn ? typeof(PluginSignInException) : typeof(PluginUnreachableException), expected), (error.GetType(), error.Message));
        Assert.DoesNotContain("body-secret", error.ToString());
        Assert.DoesNotContain(FakeGitLab.Token, error.ToString());
    }

    [Theory, InlineData("13.0.0"), InlineData("19.7.1-ee")]
    public async Task Version_IsRead(string version)
    {
        _host.Version = version;
        using var api = await ConnectAsync();

        Assert.Equal(version, await api.GetVersionAsync(CancellationToken.None));
        Assert.Equal(new Person(1, "ming", "王小明"), await api.GetMeAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Todos_AreRead()
    {
        var web = _host.AddProject(7, "shop/web");
        var mr = _host.AddMergeRequest(web, 12, description: "說明", branch: "checkout");
        _host.AddTodo("review_requested", mr);
        _host.AddTodo("mentioned", mr, noteId: 345, body: "@ming 看一下");
        _host.AddLooseTodo("ssh_key_expiring_soon", "Key", "我的筆電", "https://gitlab.example.com/-/user_settings/ssh_keys/5");
        using var api = await ConnectAsync();

        var todos = await api.GetPendingTodosAsync(CancellationToken.None);

        Assert.True(todos.IsComplete);
        var (loose, mentioned, review) = (todos.Items[0], todos.Items[1], todos.Items[2]);
        Assert.Equal(("review_requested", "李小華", 7, "shop/web", "加上結帳頁", "說明", "checkout", 0L), (review.Action, review.Author.Name, review.ProjectId, review.ProjectPath, review.Title, review.Description, review.Branch, review.NoteId));
        Assert.Equal(new ItemRef(7, ItemKind.MergeRequest, 12), review.Item);
        Assert.Equal((345L, "@ming 看一下"), (mentioned.NoteId, mentioned.Body));
        Assert.Equal((null, "", "我的筆電"), (loose.Item, loose.ProjectPath, loose.Body));
    }

    // 舊版沒有的欄位、以後新增的種類，都不能讓整份清單讀不出來
    [Fact]
    public async Task Todos_WithMissingFields_AreStillRead()
    {
        using var api = await ConnectAsync();
        _host.Intercept = r => r.Path == "/api/v4/todos" ? FakeHost.Reply(HttpStatusCode.OK, """[{"id":9,"action_name":"something_new","target_type":"Ai::Thing","extra":{"a":[1]}},{"id":8},"奇怪的東西"]""") : null;

        var todos = await api.GetPendingTodosAsync(CancellationToken.None);

        Assert.Equal([(9L, "something_new", "有人"), (8L, "", "有人")], todos.Items.Select(t => (t.Id, t.Action, t.Author.Name)));
    }

    [Theory, InlineData(230, 230, true), InlineData(700, 500, false)]
    public async Task Todos_ArePaged_UpToALimit(int count, int read, bool isComplete)
    {
        var mr = _host.AddMergeRequest(_host.AddProject(7, "shop/web"), 12);
        for (var i = 0; i < count; i++) _host.AddTodo("mentioned", mr);
        using var api = await ConnectAsync();

        var todos = await api.GetPendingTodosAsync(CancellationToken.None);

        Assert.Equal((read, isComplete), (todos.Items.Count, todos.IsComplete));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Activities_OfOldAndNewVersions_ReadTheSame(bool isOld)
    {
        _host.IsOld = isOld;
        var web = _host.AddProject(7, "shop/web");
        var (mr, issue) = (_host.AddMergeRequest(web, 12), _host.AddIssue(web, 34));
        _host.Comment(mr, FakeGitLab.Hua, "看起來不錯", "DiffNote");
        _host.AddEvent("closed", issue, FakeGitLab.Hua);
        _host.AddEvent("accepted", mr, FakeGitLab.Hua);
        _host.AddEvent("approved", mr, FakeGitLab.Hua);
        _host.AddEvent("opened", issue, FakeGitLab.Hua);
        _host.Push(web, "main", FakeGitLab.Me);
        _host.Push(web, "feature", FakeGitLab.Me, "pushed new");
        _host.CommentElsewhere(web, FakeGitLab.Hua, "這個 commit 有問題", "Commit");
        _host.AddEvent("joined", issue, FakeGitLab.Hua);
        using var api = await ConnectAsync();

        var read = (await api.GetLatestActivitiesAsync(CancellationToken.None)).Reverse().ToList();

        var (mrRef, issueRef) = (new ItemRef(7, ItemKind.MergeRequest, 12), new ItemRef(7, ItemKind.Issue, 34));
        Assert.Equal(
            [
                (ActivityKind.Commented, mrRef, "加上結帳頁", ""), (ActivityKind.Closed, issueRef, "按鈕按不下去", ""), (ActivityKind.Merged, mrRef, "加上結帳頁", ""),
                (ActivityKind.Approved, mrRef, "加上結帳頁", ""), (ActivityKind.Opened, issueRef, "按鈕按不下去", ""), (ActivityKind.Pushed, null, "", "main"),
                (ActivityKind.Pushed, null, "", "feature"), (ActivityKind.Commented, null, "", ""), (ActivityKind.Other, issueRef, "按鈕按不下去", ""),
            ],
            read.Select(a => (a.Kind, a.Item, a.Title, a.Branch)));
        Assert.Equal(("看起來不錯", "Commit"), (read[0].Body, read[7].NotedOn));
        Assert.True(read[0].NoteId > 0);

        // 13.3 以前的動態沒有編號，要自己湊一個不會變、也不會重複的
        Assert.Equal(read.Count, read.Select(a => a.Key).Distinct().Count());
        Assert.Equal(read.Select(a => a.Key), (await api.GetLatestActivitiesAsync(CancellationToken.None)).Reverse().Select(a => a.Key));
    }

    [Fact]
    public async Task ProjectActivities_StopAtTheGivenTime()
    {
        var web = _host.AddProject(7, "shop/web");
        var mr = _host.AddMergeRequest(web, 12);
        for (var i = 0; i < 250; i++)
        {
            _host.Comment(mr, FakeGitLab.Hua, $"第 {i} 則");
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        using var api = await ConnectAsync();
        var read = (await api.GetProjectActivitiesAsync(7, Start.AddMinutes(200), CancellationToken.None))!;

        Assert.Equal(50, read.Count);
        Assert.All(read, a => Assert.True(a.At >= Start.AddMinutes(200)));
        Assert.Single(_host.Requests, r => r.Path.EndsWith("/events"));
        Assert.Equal("2026-12-26", _host.Requests[^1].Query("after"));
    }

    [Fact]
    public async Task Projects_KnowTheirGroups()
    {
        _host.AddProject(7, "shop/tools/cli", names: "商店 / 工具 / cli");
        _host.AddProject(8, "ming/notes", isPersonal: true);
        using var api = await ConnectAsync();

        var projects = (await api.GetProjectsAsync(null, 100, CancellationToken.None)).OrderBy(p => p.Id).ToList();

        Assert.Equal(("shop/tools/cli", "cli", "商店 / 工具 / cli"), (projects[0].Path, projects[0].Name, projects[0].Names));
        Assert.Equal(["shop/tools", "shop"], projects[0].Groups);
        Assert.Empty(projects[1].Groups);
        Assert.Equal(projects[0].Path, (await api.GetProjectAsync(7, CancellationToken.None))!.Path);
        Assert.Null(await api.GetProjectAsync(99, CancellationToken.None));
    }

    [Fact]
    public async Task Levels_AreRead()
    {
        var web = _host.AddProject(7, "shop/web", level: "custom");
        (web.LevelEvents["new_note"], web.LevelEvents["new_issue"], web.LevelEvents["failed_pipeline"]) = (true, false, null);
        _host.GroupLevels["shop/tools"] = "watch";
        using var api = await ConnectAsync();

        var level = (await api.GetProjectLevelAsync(7, CancellationToken.None))!;

        Assert.Equal("custom", level.Name);
        Assert.Equal([("new_note", true), ("new_issue", false)], level.Events.Select(e => (e.Key, e.Value)));
        Assert.Equal("watch", (await api.GetGroupLevelAsync("shop/tools", CancellationToken.None))!.Name);
        Assert.Contains("/api/v4/groups/shop%2Ftools/notification_settings", _host.Requests[^1].Path);
        Assert.Equal("participating", (await api.GetGlobalLevelAsync(CancellationToken.None)).Name);
    }

    [Fact]
    public async Task Item_IsRead_OrNullWhenHidden()
    {
        var mr = _host.AddMergeRequest(_host.AddProject(7, "shop/web"), 12, description: "說明", isSubscribed: true);
        using var api = await ConnectAsync();

        var item = (await api.GetItemAsync(new ItemRef(7, ItemKind.MergeRequest, 12), CancellationToken.None))!;
        Assert.Equal(("加上結帳頁", "說明", 2L, true, mr.CreatedAt), (item.Title, item.Description, item.AuthorId, item.IsSubscribed, item.CreatedAt));
        Assert.Equal(item, await api.FindMergeRequestAsync(7, "checkout", CancellationToken.None));
        Assert.Null(await api.FindMergeRequestAsync(7, "沒有的分支", CancellationToken.None));

        mr.IsHidden = true;
        Assert.Null(await api.GetItemAsync(new ItemRef(7, ItemKind.MergeRequest, 12), CancellationToken.None));
    }

    [Fact]
    public async Task Pipelines_AreRead()
    {
        var web = _host.AddProject(7, "shop/web");
        _host.RunPipeline(web, "failed", id: 50);
        _host.RunPipeline(web, "canceled", id: 51);
        _host.RunPipeline(web, "success", id: 52, by: FakeGitLab.Hua);
        var mine = _host.RunPipeline(web, "success", id: 53);
        using var api = await ConnectAsync();

        var pipelines = (await api.GetPipelinesAsync(7, "ming", Start.AddMinutes(-1), CancellationToken.None))!;

        Assert.Equal([53, 51, 50], pipelines.Select(p => p.Id));
        Assert.Equal((7L, "success", "main"), (pipelines[0].ProjectId, pipelines[0].Status, pipelines[0].Branch));
        Assert.Equal("success", await api.GetPreviousStatusAsync(pipelines[0], CancellationToken.None));
        Assert.Equal("failed", await api.GetPreviousStatusAsync(pipelines[0] with { Id = 52 }, CancellationToken.None));
        Assert.Null(await api.GetPreviousStatusAsync(pipelines[0] with { Id = 50 }, CancellationToken.None));
    }

    [Fact]
    public async Task MarkDone_WithAReadOnlyToken_SaysWhichScopeIsNeeded()
    {
        var todo = _host.AddTodo("assigned", _host.AddIssue(_host.AddProject(7, "shop/web"), 34));
        using var api = await ConnectAsync();

        Assert.True(await api.MarkDoneAsync(todo.Id, CancellationToken.None));
        Assert.False(await api.MarkDoneAsync(todo.Id, CancellationToken.None));

        _host.Intercept = _ => FakeHost.Reply(HttpStatusCode.Forbidden, """{"error":"insufficient_scope"}""");
        var error = await Assert.ThrowsAsync<PluginSignInException>(() => api.MarkDoneAsync(1, CancellationToken.None));
        Assert.Equal("這把 token 的權限不夠，要勾 api", error.Message);
    }
}
