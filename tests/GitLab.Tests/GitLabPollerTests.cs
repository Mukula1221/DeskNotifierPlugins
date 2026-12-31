using System.Net;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Tests;

public class GitLabPollerTests
{
    private static readonly FakePerson Hua = FakeGitLab.Hua;
    private static readonly FakePerson Me = FakeGitLab.Me;

    private readonly Bench _bench = new();

    private FakeGitLab Host => _bench.Host;

    private static IEnumerable<string> Titles(PollResult result) => result.Items.Select(i => i.Title);

    [Fact]
    public async Task FirstPoll_OnlyRemembersThePosition()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        Host.AddTodo("review_requested", mr);
        Host.Comment(mr, Hua, "舊的留言");

        Assert.Empty((await _bench.PollAsync()).Items);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    /// <summary>設計「通知的寫法」：每一種事的標題、內文和要開的網址，以及拿掉勾之後就不通知。</summary>
    [Theory]
    [InlineData("review", "李小華 請你 review web!12", "加上結帳頁\n這個 MR 加了結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("review:approval", "李小華 請你核准 web!12", "加上結帳頁\n這個 MR 加了結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("assigned", "李小華 把 web#34 指派給你", "按鈕按不下去\n點了沒反應", "/shop/web/-/issues/34")]
    [InlineData("mentioned", "李小華 在 web!12 提到你", "加上結帳頁\n@ming 看一下", "/shop/web/-/merge_requests/12#note_")]
    [InlineData("reviewed", "李小華 核准 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("reviewed:changes", "李小華 要求修改 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("reviewed:submitted", "李小華 審查了 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("blocked", "web!12 不能合併", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("pipelineFailed", "web!12 的 pipeline 失敗", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("comments", "李小華 在 web!12 留言", "加上結帳頁\n看起來不錯", "/shop/web/-/merge_requests/12#note_")]
    [InlineData("newIssue", "李小華 開了 web#50", "新的 issue\n說明在這裡", "/shop/web/-/issues/50")]
    [InlineData("newMr", "李小華 開了 web!51", "新的 MR\n說明在這裡", "/shop/web/-/merge_requests/51")]
    [InlineData("issueState", "李小華 關閉 web#34", "按鈕按不下去", "/shop/web/-/issues/34")]
    [InlineData("issueState:reopened", "李小華 重新打開 web#34", "按鈕按不下去", "/shop/web/-/issues/34")]
    [InlineData("mrState", "李小華 合併 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("mrState:closed", "李小華 關閉 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("mrPushed", "李小華 推了新的 commit 到 web!12", "加上結帳頁", "/shop/web/-/merge_requests/12")]
    [InlineData("other", "SSH key 快到期", "我的筆電", "/-/user_settings/ssh_keys/5")]
    public async Task EachTopic_IsWrittenAsDesigned_AndCanBeTurnedOff(string scenario, string title, string body, string path)
    {
        var topic = scenario.Split(':')[0];
        foreach (var isOn in new[] { true, false })
        {
            var bench = new Bench();
            var host = bench.Host;
            host.GlobalLevel = "watch";
            bench.Choose(isOn ? [topic] : [.. new[] { "review", "assigned", "mentioned", "reviewed", "blocked", "pipelineFailed", "comments", "newIssue", "newMr", "issueState", "mrState", "mrPushed", "other" }.Where(t => t != topic)]);
            var web = host.AddProject(7, "shop/web");
            var mr = host.AddMergeRequest(web, 12, author: Me, description: "這個 MR 加了**結帳頁**");
            var issue = host.AddIssue(web, 34, description: "點了沒反應");
            await bench.PollAsync();

            switch (scenario)
            {
                case "review": host.AddTodo("review_requested", mr); break;
                case "review:approval": host.AddTodo("approval_required", mr); break;
                case "assigned": host.AddTodo("assigned", issue); break;
                case "mentioned": host.AddTodo("mentioned", mr, noteId: 345, body: "@ming 看一下"); break;
                case "reviewed": host.AddEvent("approved", mr, Hua); break;
                case "reviewed:changes": host.AddTodo("review_changes_requested", mr); break;
                case "reviewed:submitted": host.AddTodo("review_submitted", mr); break;
                case "blocked": host.AddTodo("unmergeable", mr, by: Me); break;
                case "pipelineFailed": host.AddTodo("build_failed", mr, by: Me); break;
                case "comments": host.Comment(mr, Hua, "看起來**不錯**"); break;
                case "newIssue": host.Open(web, "Issue", 50, Hua, "新的 issue", "說明在這裡"); break;
                case "newMr": host.Open(web, "MergeRequest", 51, Hua, "新的 MR", "說明在這裡"); break;
                case "issueState": host.AddEvent("closed", issue, Hua); break;
                case "issueState:reopened": host.AddEvent("opened", issue, Hua); break;
                case "mrState": host.AddEvent("accepted", mr, Hua); break;
                case "mrState:closed": host.AddEvent("closed", mr, Hua); break;
                case "mrPushed": host.Push(web, "checkout", Hua); break;
                case "other": host.AddLooseTodo("ssh_key_expiring_soon", "Key", "我的筆電", "https://gitlab.example.com/-/user_settings/ssh_keys/5"); break;
            }

            var result = await bench.PollAsync();
            if (!isOn)
            {
                Assert.Empty(result.Items);
                continue;
            }

            var item = Assert.Single(result.Items);
            Assert.Equal((title, body), (item.Title, item.Body));
            Assert.StartsWith(path, item.OpenUri.PathAndQuery + item.OpenUri.Fragment, StringComparison.Ordinal);
            Assert.Equal("gitlab.example.com", item.OpenUri.Host);
            Assert.Equal("則", item.Kind.Unit);
        }
    }

    [Fact]
    public async Task Content_IsTheWholeComment()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        Host.Comment(mr, Hua, "第一段\n\n- 一\n- **二**");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal(("第一段\n\n- 一\n- **二**", ContentFormat.Markdown), (item.Content!.Text, item.Content.Format));
        Assert.Equal("加上結帳頁\n第一段 - 一 - 二", item.Body);
    }

    [Theory]
    [InlineData("watch", 2)]
    [InlineData("participating", 1)]
    [InlineData("mention", 0)]
    [InlineData("disabled", 0)]
    public async Task ProjectLevel_DecidesWhichCommentsAreSent(string level, int expected)
    {
        var web = Host.AddProject(7, "shop/web", level);
        var (mine, others) = (Host.AddMergeRequest(web, 12, isSubscribed: true), Host.AddMergeRequest(web, 13, isSubscribed: false));
        await _bench.PollAsync();
        Host.Comment(mine, Hua, "一");
        Host.Comment(others, Hua, "二");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Fact]
    public async Task CustomLevel_SendsWhatIsCheckedOnGitLab()
    {
        var web = Host.AddProject(7, "shop/web", "custom");
        (web.LevelEvents["new_issue"], web.LevelEvents["new_note"], web.LevelEvents["new_merge_request"]) = (true, null, false);
        var others = Host.AddMergeRequest(web, 13, isSubscribed: false);
        await _bench.PollAsync();
        Host.Comment(others, Hua, "沒勾留言");
        Host.Open(web, "Issue", 50, Hua);
        Host.Open(web, "MergeRequest", 51, Hua);

        Assert.Equal(["李小華 開了 web#50"], Titles(await _bench.PollAsync()));
    }

    // 專案是 Global 時一層一層往上找，用第一個不是 Global 的
    [Theory]
    [InlineData("shop/tools", "watch", "disabled", 1)]
    [InlineData("shop", "watch", "disabled", 1)]
    [InlineData("shop", "global", "watch", 1)]
    [InlineData("shop", "global", "participating", 0)]
    [InlineData("other", "watch", "participating", 0)]
    public async Task GlobalProject_InheritsFromGroups_ThenTheAccount(string group, string groupLevel, string accountLevel, int expected)
    {
        Host.GroupLevels[group] = groupLevel;
        Host.GlobalLevel = accountLevel;
        var others = Host.AddMergeRequest(Host.AddProject(7, "shop/tools/cli"), 13, isSubscribed: false);
        await _bench.PollAsync();
        Host.Comment(others, Hua, "一");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Theory]
    [InlineData("mine", "disabled", 1)]
    [InlineData("mine", "watch", 1)]
    [InlineData("all", "disabled", 2)]
    public async Task Scope_CanIgnoreTheSettingsOnGitLab(string scope, string level, int expected)
    {
        _bench.Settings["scope"] = scope;
        var web = Host.AddProject(7, "shop/web", level);
        var (mine, others) = (Host.AddMergeRequest(web, 12, isSubscribed: true), Host.AddMergeRequest(web, 13, isSubscribed: false));
        await _bench.PollAsync();
        Host.Comment(mine, Hua, "一");
        Host.Comment(others, Hua, "二");
        var asked = new List<string>();
        Host.Intercept = r =>
        {
            asked.Add(r.Path);
            return null;
        };

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
        Assert.DoesNotContain(asked, p => p.EndsWith("notification_settings"));
    }

    [Fact]
    public async Task ChangedLevel_TakesEffectAfterTenMinutes()
    {
        var web = Host.AddProject(7, "shop/web", "watch");
        var others = Host.AddMergeRequest(web, 13, isSubscribed: false);
        await _bench.PollAsync();
        Host.Comment(others, Hua, "一");
        Assert.Single((await _bench.PollAsync()).Items);

        web.Level = "participating";
        Host.Comment(others, Hua, "二");
        Assert.Single((await _bench.PollAsync()).Items);

        _bench.Time.Advance(TimeSpan.FromMinutes(10));
        Host.Comment(others, Hua, "三");
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Theory]
    [InlineData("all", 3)]
    [InlineData("only", 1)]
    [InlineData("except", 2)]
    public async Task Projects_CanBeChosen(string mode, int expected)
    {
        _bench.Settings["projects"] = mode;
        _bench.Settings["onlyProjects"] = _bench.Settings["exceptProjects"] = """["shop"]""";
        var (web, lab) = (Host.AddProject(7, "shop/web"), Host.AddProject(8, "lab/try"));
        await _bench.PollAsync();
        Host.AddTodo("assigned", Host.AddIssue(web, 34));
        Host.AddTodo("assigned", Host.AddIssue(lab, 35));
        Host.AddLooseTodo("ssh_key_expired", "Key", "我的筆電", "https://gitlab.example.com/-/user_settings/ssh_keys/5");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Fact]
    public async Task OwnActions_AreNotSent()
    {
        Host.GlobalLevel = "watch";
        var web = Host.AddProject(7, "shop/web");
        var issue = Host.AddIssue(web, 34);
        await _bench.PollAsync();
        Host.Comment(issue, Me, "我自己留的");
        Host.AddEvent("closed", issue, Me);
        Host.AddTodo("marked", issue, by: Me);
        Host.AddTodo("assigned", issue, by: Me);

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    // 17.8 之前，同一張單的待辦還沒完成時，再提到你不會多一筆待辦
    [Fact]
    public async Task MentionWithoutATodo_IsFoundInTheComment()
    {
        Host.IsOld = true;
        var others = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 13, isSubscribed: false);
        await _bench.PollAsync();
        Host.Comment(others, Hua, "@ming 再看一次");

        Assert.Equal(["李小華 在 web!13 提到你"], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task CommentThatIsAlsoATodo_IsSentOnce_EvenWhenTheTodoComesLater()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        var first = Host.Comment(mr, Hua, "@ming 一");
        Host.AddTodo("mentioned", mr, noteId: first.NoteId, body: "@ming 一");
        var second = Host.Comment(mr, Hua, "@ming 二");

        Assert.Equal(["李小華 在 web!12 提到你", "李小華 在 web!12 提到你"], Titles(await _bench.PollAsync()));

        // 第二則的待辦晚一輪才出現：不再通知一次，但是待辦完成時要一起標成已讀
        var late = Host.AddTodo("mentioned", mr, noteId: second.NoteId, body: "@ming 二");
        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Todos.Remove(late);
        Assert.Equal([$"note-{second.NoteId}"], (await _bench.PollAsync()).ReadElsewhere);
    }

    [Fact]
    public async Task OpenedAndAskedForReview_IsSentOnce()
    {
        Host.GlobalLevel = "watch";
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        var mr = Host.Open(web, "MergeRequest", 51, Hua, "新的 MR");
        Host.AddTodo("review_requested", mr);

        Assert.Equal(["李小華 請你 review web!51"], Titles(await _bench.PollAsync()));
    }

    // 兩件事只留一件時，不能留下使用者關掉的那一件，不然兩件都不會跳
    [Theory]
    [InlineData("newMr", "李小華 開了 web!51")]
    [InlineData("review", "李小華 請你 review web!51")]
    public async Task OpenedAndAskedForReview_WithOneTurnedOff_SendsTheOther(string topic, string expected)
    {
        _bench.Choose(topic);
        Host.GlobalLevel = "watch";
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        Host.AddTodo("review_requested", Host.Open(web, "MergeRequest", 51, Hua, "新的 MR"));

        Assert.Equal([expected], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task ReviewWithComments_WhenCommentsAreOff_SaysReviewed()
    {
        _bench.Choose("reviewed");
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12, author: Me);
        await _bench.PollAsync();
        Host.AddTodo("review_submitted", mr);
        Host.Comment(mr, Hua, "這裡要改", "DiffNote");

        Assert.Equal(["李小華 審查了 web!12"], Titles(await _bench.PollAsync()));
    }

    [Theory, InlineData("review_submitted"), InlineData("review_approved")]
    public async Task ApprovedInAReview_IsSentOnce(string action)
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12, author: Me);
        await _bench.PollAsync();
        Host.AddTodo(action, mr);
        Host.AddEvent("approved", mr, Hua);

        Assert.Equal(["李小華 核准 web!12"], Titles(await _bench.PollAsync()));
    }

    // 審查時留了言，留言已經各跳一則，不用再說一次「審查了」
    [Fact]
    public async Task ReviewWithComments_OnlySendsTheComments()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12, author: Me);
        await _bench.PollAsync();
        Host.Comment(mr, Hua, "這裡要改", "DiffNote");
        Host.AddTodo("review_submitted", mr);

        Assert.Equal(["李小華 在 web!12 留言"], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task QuietRound_AsksOnlyTwice()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        for (var i = 0; i < 30; i++) Host.Comment(mr, Hua, $"舊的 {i}");
        await _bench.PollAsync();
        _bench.Time.Advance(TimeSpan.FromHours(1));

        var asked = new List<string>();
        Host.Intercept = r =>
        {
            asked.Add(r.Path);
            return null;
        };
        await _bench.PollAsync();

        Assert.Equal(["/api/v4/todos", "/api/v4/events"], asked);
    }

    // 一次查所有專案的動態只有 20 筆，離線一晚上之後要逐個專案補
    [Fact]
    public async Task ManyActivitiesWhileOffline_AreAllFound()
    {
        var items = Enumerable.Range(1, 3).Select(i => Host.AddMergeRequest(Host.AddProject(i, $"shop/p{i}"), 12)).ToList();
        await _bench.PollAsync();
        _bench.Restart();
        for (var i = 0; i < 60; i++)
        {
            Host.Comment(items[i % 3], Hua, $"第 {i} 則");
            _bench.Time.Advance(TimeSpan.FromMinutes(5));
        }

        var result = await _bench.PollAsync();

        Assert.Equal(60, result.Items.Count);
        Assert.Equal(result.Items.OrderBy(i => i.Time), result.Items);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task TooManyAtOnce_KeepsTheNewest_AndLogsHowManyWereSkipped()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        for (var i = 1; i <= 230; i++) Host.Comment(mr, Hua, $"第 {i} 則");

        var result = await _bench.PollAsync();

        Assert.Equal(200, result.Items.Count);
        Assert.EndsWith("第 230 則", result.Items[^1].Body);
        Assert.Contains("一次有 230 則，只通知最新的 200 則", _bench.Logs);
    }

    [Fact]
    public async Task DoneTodo_IsReadElsewhere()
    {
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        var (kept, done) = (Host.AddTodo("assigned", Host.AddIssue(web, 34)), Host.AddTodo("review_requested", Host.AddMergeRequest(web, 12)));
        await _bench.PollAsync();

        Host.Todos.Remove(done);
        Assert.Equal([$"todo-{done.Id}"], (await _bench.PollAsync()).ReadElsewhere);
        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);
        Host.Todos.Remove(kept);
        Assert.Equal([$"todo-{kept.Id}"], (await _bench.PollAsync()).ReadElsewhere);
    }

    // 待辦太多，只讀得到新的 500 筆時，比較舊的不能當成已經完成
    [Fact]
    public async Task TodoBeyondTheLastPage_IsNotTakenAsDone()
    {
        var issue = Host.AddIssue(Host.AddProject(7, "shop/web"), 34);
        await _bench.PollAsync();
        Host.AddTodo("assigned", issue);
        await _bench.PollAsync();
        for (var i = 0; i < 500; i++) Host.AddTodo("marked", issue, by: Me);

        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);
    }

    [Fact]
    public async Task OwnComment_MarksTheEarlierOnesOfThatItemRead()
    {
        var web = Host.AddProject(7, "shop/web");
        var (mr, other) = (Host.AddMergeRequest(web, 12), Host.AddMergeRequest(web, 13));
        await _bench.PollAsync();
        var asked = Host.Comment(mr, Hua, "這樣可以嗎");
        Host.Comment(other, Hua, "另一個 MR");
        await _bench.PollAsync();

        Host.Comment(mr, Me, "可以");
        var result = await _bench.PollAsync();

        Assert.Equal([$"note-{asked.NoteId}"], result.ReadElsewhere);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Pipelines_OfProjectsIPushedTo_AreWatched()
    {
        _bench.Choose("pipelineFailed", "pipelineSucceeded");
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        Host.Push(web, "main", Me);
        Host.RunPipeline(web, "running", id: 60);
        Assert.Empty((await _bench.PollAsync()).Items);

        Host.RunPipeline(web, "failed", id: 60);
        var failed = Assert.Single((await _bench.PollAsync()).Items);
        Assert.Equal(("web 的 pipeline 失敗", "分支 main", "/shop/web/-/pipelines/60"), (failed.Title, failed.Body, failed.OpenUri.AbsolutePath));

        _bench.Time.Advance(TimeSpan.FromMinutes(6));
        Host.RunPipeline(web, "success", id: 61);
        Assert.Equal(["web 的 pipeline 修好了"], Titles(await _bench.PollAsync()));

        Host.RunPipeline(web, "success", id: 62);
        Host.RunPipeline(web, "success", id: 63, by: Hua);
        Assert.Equal(["web 的 pipeline 成功"], Titles(await _bench.PollAsync()));
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    // 預設不通知成功，但是修好了要通知
    [Fact]
    public async Task Pipelines_SucceededIsOffByDefault()
    {
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        Host.Push(web, "main", Me);
        Host.RunPipeline(web, "success", id: 60);

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    // MR 的 pipeline 失敗，待辦和 pipeline 清單會各出現一次，先後也不一定
    [Theory, InlineData(true), InlineData(false)]
    public async Task FailedPipelineOfAMergeRequest_IsSentOnce(bool todoComesFirst)
    {
        var web = Host.AddProject(7, "shop/web");
        var mr = Host.AddMergeRequest(web, 12, author: Me, branch: "checkout");
        await _bench.PollAsync();
        Host.Push(web, "checkout", Me);
        await _bench.PollAsync();

        var sent = new List<string>();
        if (todoComesFirst) Host.AddTodo("build_failed", mr, by: Me);
        else Host.RunPipeline(web, "failed", "checkout", id: 60);
        sent.AddRange(Titles(await _bench.PollAsync()));
        if (todoComesFirst) Host.RunPipeline(web, "failed", "checkout", id: 60);
        else Host.AddTodo("build_failed", mr, by: Me);
        sent.AddRange(Titles(await _bench.PollAsync()));

        Assert.Single(sent);
    }

    [Fact]
    public async Task Pipelines_AreNotAskedForADayAfterMyLastPush()
    {
        var web = Host.AddProject(7, "shop/web");
        await _bench.PollAsync();
        Host.Push(web, "main", Me);
        await _bench.PollAsync();
        _bench.Time.Advance(TimeSpan.FromHours(25));
        var asked = new List<string>();
        Host.Intercept = r =>
        {
            asked.Add(r.Path);
            return null;
        };

        await _bench.PollAsync();

        Assert.DoesNotContain(asked, p => p.EndsWith("/pipelines"));
    }

    [Fact]
    public async Task CommentOnACommit_IsSentOnlyWhenWatching()
    {
        var (web, lab) = (Host.AddProject(7, "shop/web", "watch"), Host.AddProject(8, "lab/try", "participating"));
        await _bench.PollAsync();
        Host.CommentElsewhere(web, Hua, "這個 commit 有問題", "Commit");
        Host.CommentElsewhere(lab, Hua, "這個 commit 有問題", "Commit");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal(("李小華 在 web 的 commit 留言", "這個 commit 有問題", "/shop/web"), (item.Title, item.Body, item.OpenUri.AbsolutePath));
    }

    [Fact]
    public async Task HiddenItem_IsStillSentWhenWatching()
    {
        Host.GlobalLevel = "watch";
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        mr.IsHidden = true;
        await _bench.PollAsync();
        Host.Comment(mr, Hua, "一");

        Assert.Single((await _bench.PollAsync()).Items);
    }

    // 查到一半斷線：這一輪不算數，下一輪從原本的位置重查
    [Fact]
    public async Task FailureHalfway_LosesNothing_AndRepeatsNothing()
    {
        var web = Host.AddProject(7, "shop/web");
        var mr = Host.AddMergeRequest(web, 12);
        await _bench.PollAsync();
        Host.AddTodo("assigned", mr);
        Host.Comment(mr, Hua, "一");
        Host.Intercept = r => r.Path.EndsWith("/merge_requests/12") ? FakeHost.Reply(HttpStatusCode.BadGateway) : null;
        await Assert.ThrowsAsync<PluginUnreachableException>(_bench.PollAsync);

        Host.Intercept = null;
        _bench.Restart();
        Assert.Equal(2, (await _bench.PollAsync()).Items.Count);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    // 專案資料會記 10 分鐘。剛好出錯一次就當成看不到的話，那個專案 10 分鐘內都不會通知
    [Theory]
    [InlineData("/api/v4/projects/7")]
    [InlineData("/api/v4/projects/7/notification_settings")]
    [InlineData("/api/v4/projects/7/merge_requests/12")]
    public async Task LookupThatFailsOnce_IsAskedAgain(string path)
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        Host.Comment(mr, Hua, "一");
        var failures = 0;
        Host.Intercept = r => r.Path == path && failures++ == 0 ? FakeHost.Reply(HttpStatusCode.InternalServerError) : null;

        Assert.Equal(["李小華 在 web!12 留言"], Titles(await _bench.PollAsync()));
        Assert.Equal(2, failures);
    }

    // 專案很大時，GitLab 查 pipeline 會查到逾時而回 500。只跳過那個專案，恢復之後再補
    [Fact]
    public async Task OneProjectGitLabCannotAnswerFor_DoesNotStopTheRest()
    {
        var (web, big) = (Host.AddProject(7, "shop/web"), Host.AddProject(8, "shop/big"));
        var mr = Host.AddMergeRequest(web, 12);
        await _bench.PollAsync();
        Host.Push(web, "main", Me);
        Host.Push(big, "main", Me);
        Host.RunPipeline(web, "failed", id: 60);
        Host.RunPipeline(big, "failed", id: 61);
        Host.Intercept = r => r.Path == "/api/v4/projects/8/pipelines" ? FakeHost.Reply(HttpStatusCode.InternalServerError) : null;
        Assert.Equal(["web 的 pipeline 失敗"], Titles(await _bench.PollAsync()));

        _bench.Time.Advance(TimeSpan.FromMinutes(30));
        Host.Comment(mr, Hua, "一");
        Assert.Equal(["李小華 在 web!12 留言"], Titles(await _bench.PollAsync()));
        Host.Intercept = null;
        Assert.Equal(["big 的 pipeline 失敗"], Titles(await _bench.PollAsync()));
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task CatchUp_SkipsTheProjectGitLabCannotAnswerFor_AndLogsIt()
    {
        var (web, big) = (Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12), Host.AddMergeRequest(Host.AddProject(8, "shop/big"), 13));
        await _bench.PollAsync();
        for (var i = 0; i < 30; i++)
        {
            Host.Comment(web, Hua, $"一 {i}");
            Host.Comment(big, Hua, $"二 {i}");
        }

        Host.Intercept = r => r.Path == "/api/v4/projects/8/events" ? FakeHost.Reply(HttpStatusCode.InternalServerError) : null;
        var result = await _bench.PollAsync();

        // 另外那 10 則是一次查所有專案時看到的
        Assert.Equal(30, result.Items.Count(i => i.Title.Contains("web")));
        Assert.Contains("專案 8 的動態查不出來，這次跳過", _bench.Logs);
    }

    // 電腦的時鐘和主機差很多時，拿本機時間去比會漏掉或重複
    [Theory, InlineData(12), InlineData(-12)]
    public async Task ClockDifference_LosesNothing(int minutes)
    {
        Host.ClockAhead = TimeSpan.FromMinutes(minutes);
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        Host.Comment(mr, Hua, "舊的");
        await _bench.PollAsync();
        for (var i = 0; i < 3; i++)
        {
            Host.Comment(mr, Hua, $"新的 {i}");
            Host.AddTodo("assigned", mr);
            Assert.Equal(2, (await _bench.PollAsync()).Items.Count);
        }
    }

    [Fact]
    public async Task TokenOfSomeoneElse_StartsOver()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        Host.AddTodo("assigned", mr);
        Host.Comment(mr, Hua, "一");
        _bench.Restart();
        Host.SignedInAs = new FakePerson(9, "lin", "林小美");

        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Comment(mr, Hua, "二");
        Assert.Single((await _bench.PollAsync()).Items);
    }

    private const string Secret = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task Images_AreLoadedFromTheProject()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        Host.Uploads[$"7/{Secret}/登入 畫面.png"] = [1, 2, 3];
        Host.Uploads[$"9/{Secret}/b.png"] = [4];
        await _bench.PollAsync();
        Host.Comment(mr, Hua, $"畫面如下：\n\n![image](/uploads/{Secret}/登入%20畫面.png){{width=900 height=600}}\n\n![別的專案](https://gitlab.example.com/-/project/9/uploads/{Secret}/b.png)\n\n![別的網站](https://other.example/c.png)");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("加上結帳頁\n畫面如下： [圖片] [圖片] [圖片]", item.Body);
        Assert.Equal(
            $"畫面如下：\n\n![image](https://gitlab.example.com/shop/web/uploads/{Secret}/登入%20畫面.png)\n\n![別的專案](https://gitlab.example.com/-/project/9/uploads/{Secret}/b.png)\n\n![別的網站](https://other.example/c.png)",
            item.Content!.Text);
        Assert.Equal(["登入 畫面.png", "b.png"], item.Content.Media.Select(m => m.Name));
        Assert.Equal([1, 2, 3], await _bench.LoadAsync(item.Content.Media[0].Reference));

        // 不是這個人看得到的專案
        Assert.Null(await _bench.LoadAsync(item.Content.Media[1].Reference));
        Assert.Null(await _bench.LoadAsync("別的插件的代號"));
        Assert.All(Host.Requests, r => Assert.Equal("gitlab.example.com", r.Address.Host));
    }

    // 17.4 以前沒有下載的 API，圖片是可以點的連結
    [Fact]
    public async Task Images_OfOldVersions_StayLinks()
    {
        Host.IsOld = true;
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        Host.Uploads[$"7/{Secret}/a.png"] = [1];
        await _bench.PollAsync();
        Host.Comment(mr, Hua, $"![image](/uploads/{Secret}/a.png)");

        var content = Assert.Single((await _bench.PollAsync()).Items).Content!;

        Assert.Equal($"![image](https://gitlab.example.com/shop/web/uploads/{Secret}/a.png)", content.Text);
        Assert.Null(await _bench.LoadAsync(content.Media[0].Reference));
    }

    // 影片和圖片同一種寫法，網頁上看副檔名
    [Fact]
    public async Task Videos_AreKnownByTheFileName()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        Host.Comment(mr, Hua, $"![操作](/uploads/{Secret}/操作.mp4)");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("加上結帳頁\n[影片]", item.Body);
        Assert.Equal((ContentMediaKind.Video, "操作.mp4"), (item.Content!.Media[0].Kind, item.Content.Media[0].Name));
    }

    // 有人故意寫這種留言時，只有那一則受影響
    [Fact]
    public async Task StrangeText_DoesNotStopTheRest()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12);
        await _bench.PollAsync();
        Host.Comment(mr, Hua, new string('[', 300_000));
        Host.Comment(mr, Hua, string.Concat(Enumerable.Repeat("> ", 50_000)) + "\u0001\u202e壞掉的字");
        Host.Comment(mr, Hua, "正常的");

        var result = await _bench.PollAsync();

        Assert.Equal(3, result.Items.Count);
        Assert.Equal("加上結帳頁\n正常的", result.Items[^1].Body);
    }

    [Fact]
    public async Task Progress_HasNoTitlesOrNames()
    {
        var mr = Host.AddMergeRequest(Host.AddProject(7, "shop/web"), 12, title: "機密標題");
        await _bench.PollAsync();
        Host.Comment(mr, Hua, "機密留言");
        await _bench.PollAsync();

        foreach (var secret in new[] { "機密", "\\u6A5F", "hua", "ming", "shop", FakeGitLab.Token }) Assert.DoesNotContain(secret, _bench.Checkpoint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_bench.Logs, l => l.Contains("機密"));
    }
}
