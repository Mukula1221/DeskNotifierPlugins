using DeskNotifier.Plugins.GitHub.Api;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitHub.Tests;

public class GitHubPollerTests
{
    private readonly Bench _bench = new();

    private FakeGitHub Host => _bench.Host;

    private static IEnumerable<string> Titles(PollResult result) => result.Items.Select(i => i.Title);

    [Fact]
    public async Task FirstPoll_OnlyRemembersThePosition()
    {
        var pr = Host.AddPullRequest(12);
        Host.Comment(pr, "octocat", "設定之前留的");

        Assert.Empty((await _bench.PollAsync()).Items);
        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Comment(pr, "octocat", "設定之後留的");
        Assert.Equal("加上結帳頁\n設定之後留的", Assert.Single((await _bench.PollAsync()).Items).Body);
    }

    private const string First = "5b923f5c-5425-41b5-9f17-17e3dee53241";
    private const string Second = "67e78e48-efb3-4696-9fc4-ed72f3ca2917";

    private static string Signed(string id) => $"https://private-user-images.githubusercontent.com/269/765-{id}.png?jwt=abc&x=1";

    private static string HtmlOf(params string[] ids) => string.Concat(ids.Select(id => $"<p><img width=\"9\" src=\"{Signed(id).Replace("&", "&amp;")}\" alt=\"image\"></p>"));

    // 留言裡的網址要登入網頁才看得到，所以另外問簽章過的網址。簽章只有 5 分鐘，每次都重新問
    [Fact]
    public async Task Images_AreLoadedFromTheSignedAddress()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        var comment = Host.Comment(pr, "octocat", $"畫面如下：\n\n<img width=\"1365\" height=\"716\" alt=\"image\" src=\"https://github.com/user-attachments/assets/{First}\" />\n\n![舊的](https://github.com/shop/web/assets/269/{Second})\n\n![徽章](https://img.example/badge.png)");
        (Host.Html[comment.Id], Host.Files[Signed(First)], Host.Files[Signed(Second)]) = (HtmlOf(First, Second), [1], [2]);

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("加上結帳頁\n畫面如下： [圖片] [圖片] [圖片]", item.Body);
        Assert.Equal($"畫面如下：\n\n![image](https://github.com/user-attachments/assets/{First})\n\n![舊的](https://github.com/shop/web/assets/269/{Second})\n\n![徽章](https://img.example/badge.png)", item.Content!.Text);
        Assert.Equal(2, item.Content.Media.Count);
        Assert.Equal([1], await _bench.LoadAsync(item.Content.Media[0].Reference));
        Assert.Equal([2], await _bench.LoadAsync(item.Content.Media[1].Reference));
        Assert.Equal(["POST api.github.com", "GET private-user-images.githubusercontent.com", "POST api.github.com", "GET private-user-images.githubusercontent.com"], Host.Requests.Select(r => $"{r.Method} {r.Address.Host}"));
        Assert.All(Host.Requests.Where(r => r.Method == "GET"), r => Assert.Null(r.Header("Authorization")));
    }

    // 說明和 review 旁邊的留言，編號和那件事的編號不一樣
    [Fact]
    public async Task Images_InTheDescriptionAndReviews_AreLoaded()
    {
        var image = $"![image](https://github.com/user-attachments/assets/{First})";
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Files[Signed(First)] = [1];
        Host.Html[Host.Open(50, isPullRequest: false, body: image).Id] = HtmlOf(First);
        Host.Html[$"{Host.Happen(pr, "PullRequestReview", "hubot", "author", state: "COMMENTED", target: image).Id}-1"] = HtmlOf(First);
        Host.Html[Host.Happen(pr, "PullRequestReview", "hubot", "author", state: "COMMENTED", body: image).Id] = HtmlOf(First);

        var items = (await _bench.PollAsync()).Items;

        Assert.Equal(3, items.Count);
        foreach (var item in items) Assert.Equal([1], await _bench.LoadAsync(Assert.Single(item.Content!.Media).Reference));
    }

    [Fact]
    public async Task Images_ThatCannotBeFound_AreNull()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        var (hidden, moved) = (Host.Comment(pr, "octocat", $"![a](https://github.com/user-attachments/assets/{First})"), Host.Comment(pr, "octocat", $"![a](https://github.com/user-attachments/assets/{First})"));

        // 主機不是 GitHub 放圖片的地方，不能連過去
        Host.Html[moved.Id] = $"<img src=\"https://evil.example/{First}.png?jwt=x\"><img src=\"https://private-user-images.githubusercontent.com.evil.example/{First}.png\">";

        foreach (var item in (await _bench.PollAsync()).Items) Assert.Null(await _bench.LoadAsync(Assert.Single(item.Content!.Media).Reference));
        foreach (var other in new[] { "public|https://evil.example/a.png", $"signed|{First}", "" }) Assert.Null(await _bench.LoadAsync(other));
        Assert.All(Host.Requests, r => Assert.Equal("api.github.com", r.Address.Host));
        Assert.NotNull(hidden);
    }

    // 自己架的 GitHub，圖片放在哪裡還沒查證
    [Fact]
    public async Task Images_OnEnterpriseServer_StayLinks()
    {
        _bench.Settings["server"] = "https://github.example.com";
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", $"<img alt=\"image\" src=\"https://github.example.com/user-attachments/assets/{First}\" />");

        var content = Assert.Single((await _bench.PollAsync()).Items).Content!;

        Assert.Equal($"![image](https://github.example.com/user-attachments/assets/{First})", content.Text);
        Assert.Empty(content.Media);
    }

    // 上傳影片之後，留言裡是單獨一行的網址。夾在句子裡的是一般的連結
    [Fact]
    public async Task Videos_AreAnAddressOnItsOwnLine()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        var comment = Host.Comment(pr, "octocat", $"操作過程：\n\nhttps://github.com/user-attachments/assets/{First}\n\n另外看 https://github.com/user-attachments/assets/{Second}");
        (Host.Html[comment.Id], Host.Files[Signed(First)]) = ($"<video src=\"{Signed(First).Replace("&", "&amp;")}\" controls></video>", [9]);

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.StartsWith("加上結帳頁\n操作過程： [影片] 另外看", item.Body, StringComparison.Ordinal);
        var video = Assert.Single(item.Content!.Media);
        Assert.Equal((ContentMediaKind.Video, $"https://github.com/user-attachments/assets/{First}"), (video.Kind, video.Address));
        Assert.Equal([9], await _bench.LoadAsync(video.Reference));
    }

    /// <summary>設計「通知的寫法」：每一種事的標題、內文和要開的網址，以及拿掉勾之後就不通知。</summary>
    [Theory]
    [InlineData("review", "octocat 請你 review web#12", "加上結帳頁\n這個 PR 加了結帳頁", "/shop/web/pull/12")]
    [InlineData("review:team", "octocat 請你的團隊 review web#12", "加上結帳頁\n這個 PR 加了結帳頁", "/shop/web/pull/12")]
    [InlineData("review:deploy", "octocat 請你核准 web 的部署", "", "/shop/web/actions")]
    [InlineData("assigned", "octocat 把 web#34 指派給你", "按鈕按不下去\n點了沒反應", "/shop/web/issues/34")]
    [InlineData("mentioned", "octocat 在 web#12 提到你", "加上結帳頁\n@ming 看一下", "/shop/web/pull/12#issuecomment-")]
    [InlineData("mentioned:opened", "octocat 在 web#50 提到你", "新的 issue\n@ming 幫忙看", "/shop/web/issues/50")]
    [InlineData("teamMentioned", "octocat 在 web#12 提到你的團隊", "加上結帳頁\n@shop/frontend 看一下", "/shop/web/pull/12#issuecomment-")]
    [InlineData("reviewed", "hubot 核准 web#12", "加上結帳頁\n可以", "/shop/web/pull/12#pullrequestreview-")]
    [InlineData("reviewed:changes", "hubot 要求修改 web#12", "加上結帳頁", "/shop/web/pull/12#pullrequestreview-")]
    [InlineData("comments", "octocat 在 web#12 留言", "加上結帳頁\n看起來不錯", "/shop/web/pull/12#issuecomment-")]
    [InlineData("comments:review", "hubot 在 web#12 留言", "加上結帳頁\n這一行要改", "/shop/web/pull/12#pullrequestreview-")]
    [InlineData("comments:commit", "web 的 commit 有新留言", "修正結帳", "/shop/web/commit/abc123")]
    [InlineData("newIssue", "octocat 開了 web#50", "新的 issue\n說明在這裡", "/shop/web/issues/50")]
    [InlineData("newPr", "octocat 開了 web#51", "新的 PR\n說明在這裡", "/shop/web/pull/51")]
    [InlineData("issueState", "octocat 關閉 web#34", "按鈕按不下去", "/shop/web/issues/34")]
    [InlineData("issueState:reopened", "octocat 重新打開 web#34", "按鈕按不下去", "/shop/web/issues/34")]
    [InlineData("prState", "octocat 合併 web#12", "加上結帳頁", "/shop/web/pull/12")]
    [InlineData("prPushed", "octocat 推了 3 個 commit 到 web#12", "加上結帳頁\n第 3 個", "/shop/web/pull/12")]
    [InlineData("releases", "web 發布 v1.2.0", "二月版\n新功能", "/shop/web/releases/tag/v1.2.0")]
    [InlineData("discussions", "web 的討論有新動靜", "大家覺得呢", "/shop/web/discussions/9")]
    [InlineData("actionsFailed", "web 的 Actions 失敗", "CI（分支 main）", "/shop/web/actions")]
    [InlineData("actionsFailed:startup", "web 的 Actions 失敗", "CI（分支 main）", "/shop/web/actions")]
    [InlineData("actionsOther", "web 的 Actions 成功", "CI（分支 main）", "/shop/web/actions")]
    [InlineData("actionsOther:cancelled", "web 的 Actions 取消了", "CI（分支 main）", "/shop/web/actions")]
    [InlineData("security", "web 有安全警示", "Potential vulnerability in lodash", "/shop/web/security/dependabot")]
    [InlineData("other", "shop 邀請你加入 web", "", "/shop/web/invitations")]
    [InlineData("other:new", "web 有新通知", "以後才有的東西", "/shop/web")]
    public async Task EachTopic_IsWrittenAsDesigned_AndCanBeTurnedOff(string scenario, string title, string body, string path)
    {
        var topic = scenario.Split(':')[0];
        foreach (var isOn in new[] { true, false })
        {
            var bench = new Bench();
            var host = bench.Host;
            bench.Choose(isOn ? [topic] : [.. Bench.EveryTopic.Where(t => t != topic)]);
            var pr = host.AddPullRequest(12, body: "這個 PR 加了**結帳頁**");
            var issue = host.AddIssue(34, body: "點了沒反應");
            host.Releases[77] = new { tag_name = "v1.2.0", name = "二月版", body = "**新功能**" };
            await bench.PollAsync();

            switch (scenario)
            {
                case "review": host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming"); break;
                case "review:team": host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "前端組", isTeam: true); break;
                case "review:deploy": host.NotifyOther("WorkflowRun", "octocat requested your review to deploy to an environment", "approval_requested"); break;
                case "assigned": host.Happen(issue, "AssignedEvent", "octocat", "assign", target: "ming"); break;
                case "mentioned": host.Comment(pr, "octocat", "@ming 看一下", "mention"); break;
                case "mentioned:opened": host.Open(50, false, title: "新的 issue", body: "@ming 幫忙看", reason: "mention"); break;
                case "teamMentioned": host.Comment(pr, "octocat", "@shop/frontend 看一下", "team_mention"); break;
                case "reviewed": host.Happen(pr, "PullRequestReview", "hubot", "author", "可以", "APPROVED"); break;
                case "reviewed:changes": host.Happen(pr, "PullRequestReview", "hubot", "author", "", "CHANGES_REQUESTED"); break;
                case "comments": host.Comment(pr, "octocat", "看起來**不錯**"); break;
                case "comments:review": host.Happen(pr, "PullRequestReview", "hubot", "author", "", "COMMENTED", target: "這一行要改"); break;
                case "comments:commit": host.NotifyOther("Commit", "修正結帳", "author", "/commits/abc123"); break;
                case "newIssue": host.Open(50, false, title: "新的 issue", body: "說明在這裡"); break;
                case "newPr": host.Open(51, true, title: "新的 PR", body: "說明在這裡"); break;
                case "issueState": host.Happen(issue, "ClosedEvent", "octocat", "author"); break;
                case "issueState:reopened": host.Happen(issue, "ReopenedEvent", "octocat", "author"); break;
                case "prState":
                    host.Happen(pr, "MergedEvent", "octocat", "author");
                    host.Happen(pr, "ClosedEvent", "octocat", "author");
                    break;
                case "prPushed":
                    for (var i = 1; i <= 3; i++) host.Happen(pr, "PullRequestCommit", "octocat", "review_requested", $"第 {i} 個");
                    break;
                case "releases": host.NotifyOther("Release", "二月版", "subscribed", "/releases/77"); break;
                case "discussions": host.NotifyOther("Discussion", "大家覺得呢", "subscribed", "/discussions/9"); break;
                case "actionsFailed": host.NotifyOther("CheckSuite", "CI workflow run failed for main branch", "ci_activity"); break;
                case "actionsFailed:startup": host.NotifyOther("CheckSuite", "CI workflow run, Attempt #2 failed at startup for main branch", "ci_activity"); break;
                case "actionsOther": host.NotifyOther("CheckSuite", "CI workflow run succeeded for main branch", "ci_activity"); break;
                case "actionsOther:cancelled": host.NotifyOther("CheckSuite", "CI workflow run cancelled for main branch", "ci_activity"); break;
                case "security": host.NotifyOther("RepositoryVulnerabilityAlert", "Potential vulnerability in lodash", "security_alert"); break;
                case "other": host.NotifyOther("RepositoryInvitation", "Invitation to join shop/web", "invitation"); break;
                case "other:new": host.NotifyOther("SomethingNew", "以後才有的東西", "something_new"); break;
            }

            var result = await bench.PollAsync();
            if (!isOn)
            {
                Assert.Empty(result.Items);
                continue;
            }

            var item = Assert.Single(result.Items);
            Assert.Equal((title, body), (item.Title, item.Body));
            Assert.StartsWith("https://github.com" + path, item.OpenUri.AbsoluteUri, StringComparison.Ordinal);
            Assert.Equal("則", item.Kind.Unit);
        }
    }

    /// <summary>私人 repo 但 token 沒有勾 repo：不知道誰做了什麼，照原因寫。</summary>
    [Theory]
    [InlineData("review_requested", "有人請你 review web#12", "review")]
    [InlineData("assign", "有人把 web#12 指派給你", "assigned")]
    [InlineData("mention", "有人在 web#12 提到你", "mentioned")]
    [InlineData("team_mention", "有人在 web#12 提到你的團隊", "teamMentioned")]
    [InlineData("author", "web#12 有新動靜", "comments")]
    [InlineData("subscribed", "web#12 有新動靜", "prState")]
    public async Task WithoutPermission_WritesTheReason(string reason, string title, string topic)
    {
        foreach (var isOn in new[] { true, false })
        {
            var bench = new Bench();
            bench.Choose(isOn ? [topic] : ["releases"]);
            var pr = bench.Host.AddPullRequest(12);
            pr.IsHidden = true;
            await bench.PollAsync();
            bench.Host.Comment(pr, "octocat", "看不到的留言", reason);

            var result = await bench.PollAsync();

            Assert.Equal(isOn ? [(title, "加上結帳頁", "/shop/web/pull/12")] : [], result.Items.Select(i => (i.Title, i.Body, i.OpenUri.AbsolutePath)));
            Assert.Empty((await bench.PollAsync()).Items);
        }
    }

    // 收件匣的原因不會變：請我 review 之後，每次有人留言，原因都還是請我 review
    [Fact]
    public async Task WithoutPermission_SaysTheSameReasonOnlyOnce()
    {
        var pr = Host.AddPullRequest(12);
        pr.IsHidden = true;
        await _bench.PollAsync();
        var titles = new List<string>();
        foreach (var reason in new[] { "review_requested", "review_requested", "mention", "mention" })
        {
            Host.Comment(pr, "octocat", "看不到的留言", reason);
            titles.AddRange(Titles(await _bench.PollAsync()));
        }

        Assert.Equal(["有人請你 review web#12", "web#12 有新動靜", "有人在 web#12 提到你", "web#12 有新動靜"], titles);
    }

    [Theory]
    [InlineData("Discussion", "/discussions/9", "有人在 web 的討論提到你", "web 的討論有新動靜")]
    [InlineData("Commit", "/commits/abc123", "有人在 web 的 commit 提到你", "web 的 commit 有新留言")]
    public async Task MentionOutsideIssues_IsSaidOnlyOnce(string type, string path, string first, string later)
    {
        await _bench.PollAsync();
        var thread = Host.NotifyOther(type, "大家覺得呢", "mention", path);
        Assert.Equal([first], Titles(await _bench.PollAsync()));
        thread.UpdatedAt = Host.Now;

        Assert.Equal([later], Titles(await _bench.PollAsync()));
    }

    // 被請過 review 的 PR，之後別人留言，收件匣的原因還是寫 review_requested
    [Fact]
    public async Task WhatHappened_MattersMoreThanTheReason()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");
        await _bench.PollAsync();
        Host.Comment(pr, "hubot", "一", "review_requested");
        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(pr, "octocat", "二", "review_requested");

        Assert.Equal(["hubot 在 web#12 留言", "octocat 在 web#12 留言"], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task ThingsAboutOthers_AndMyOwn_AreNotSent()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "subscribed", target: "hubot");
        Host.Happen(pr, "AssignedEvent", "octocat", "subscribed", target: "hubot");
        Host.Comment(pr, "Ming", "我自己留的");
        Host.Open(50, false, author: "ming", reason: "author");

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task OpenedAndAskedForReview_IsSentOnce()
    {
        await _bench.PollAsync();
        var pr = Host.Open(51, true, title: "新的 PR");
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");

        Assert.Equal(["octocat 請你 review web#51"], Titles(await _bench.PollAsync()));
    }

    // commit 只有寫的時間。寫好放了幾天才推上來，也要看得出是推了 commit，不能寫成「有新動靜」而繞過開關
    [Theory, InlineData(true), InlineData(false)]
    public async Task CommitsWrittenDaysAgo_AreStillAPush(bool isOn)
    {
        _bench.Choose(isOn ? "prPushed" : "comments");
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        pr.Events.Add(new FakeEvent("N_1", "PullRequestCommit", "octocat", Host.Now.AddDays(-2), "放了兩天"));
        Host.Notify(pr, "author");
        Assert.Equal(isOn ? ["web#12 有新的 commit"] : [], Titles(await _bench.PollAsync()));

        // 看過一次之後，就知道多了哪幾個。GitHub 照寫的時間排，新推的不一定在最後面
        pr.Events.InsertRange(0, [new FakeEvent("N_2", "PullRequestCommit", "octocat", Host.Now.AddDays(-4), "放了四天"), new FakeEvent("N_3", "PullRequestCommit", "octocat", Host.Now.AddDays(-3), "放了三天")]);
        Host.Notify(pr, "author");
        Assert.Equal(isOn ? ["octocat 推了 2 個 commit 到 web#12"] : [], Titles(await _bench.PollAsync()));

        // 沒有多出 commit，就是別的事。不知道是什麼也要說一聲
        Host.Notify(pr, "author");
        Assert.Equal(["web#12 有新動靜"], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task OpenedWithCommits_IsSentOnce()
    {
        _bench.Choose("newPr", "prPushed");
        await _bench.PollAsync();
        Host.Happen(Host.Open(51, true), "PullRequestCommit", "octocat", "subscribed", "第一個");

        Assert.Equal(["octocat 開了 web#51"], Titles(await _bench.PollAsync()));
    }

    // GitHub 有時會把同一筆再更新一次，但是沒有新的事
    [Fact]
    public async Task UpdatedAgainWithoutAnythingNew_IsNotSentAgain()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        Assert.Single((await _bench.PollAsync()).Items);
        Host.Notify(pr, "author");

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    // 收件匣比時間軸晚更新時，跟合併一起記的那筆關閉，不能到下一輪又跳一次
    [Fact]
    public async Task MergeSeenBeforeTheInboxCatchesUp_IsSentOnce()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        _bench.Time.Advance(TimeSpan.FromSeconds(5));
        pr.Events.Add(new FakeEvent("N_1", "MergedEvent", "octocat", Host.Now));
        pr.Events.Add(new FakeEvent("N_2", "ClosedEvent", "octocat", Host.Now));
        Assert.Equal(["octocat 在 web#12 留言", "octocat 合併 web#12"], Titles(await _bench.PollAsync()));
        Host.Notify(pr, "author");

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Theory]
    [InlineData("newPr", "octocat 開了 web#51")]
    [InlineData("review", "octocat 請你 review web#51")]
    public async Task OpenedAndAskedForReview_WithOneTurnedOff_SendsTheOther(string topic, string expected)
    {
        _bench.Choose(topic);
        await _bench.PollAsync();
        Host.Happen(Host.Open(51, true, title: "新的 PR"), "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");

        Assert.Equal([expected], Titles(await _bench.PollAsync()));
    }

    // 設了 CODEOWNERS 的 repo，開一個 PR 常常同時請好幾個團隊，GitHub 每個團隊各記一筆
    [Theory]
    [InlineData(true, "octocat 請你 review web#12")]
    [InlineData(false, "octocat 請你的團隊 review web#12")]
    public async Task SeveralAskedAtOnce_IsSentOnce(bool alsoMe, string expected)
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        if (alsoMe) Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "前端組", isTeam: true);
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "後端組", isTeam: true);

        Assert.Equal([expected], Titles(await _bench.PollAsync()));
    }

    // 剛被請 review 的 PR，更早之前的留言不用一起跳出來
    [Fact]
    public async Task EventsBeforeTheNotification_AreNotSent()
    {
        await _bench.PollAsync();
        var pr = Host.AddPullRequest(12);
        pr.Events.Add(new FakeEvent("N_1", "IssueComment", "hubot", Host.Now.AddHours(-3), "三小時前的留言"));
        _bench.Time.Advance(TimeSpan.FromHours(1));
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");

        Assert.Equal(["octocat 請你 review web#12"], Titles(await _bench.PollAsync()));
    }

    // 收件匣晚幾分鐘才出現時，還是要知道發生了什麼事
    [Fact]
    public async Task InboxThatIsLate_StillTellsWhatHappened()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "晚到的留言");
        var thread = Host.Threads[0];
        thread.IsUnread = false;
        for (var i = 0; i < 3; i++) await _bench.PollAsync();
        thread.IsUnread = true;

        Assert.Equal(["octocat 在 web#12 留言"], Titles(await _bench.PollAsync()));
    }

    [Theory, InlineData("server", 3), InlineData("mine", 2)]
    public async Task Scope_Mine_LeavesOutWhatIOnlyWatch(string scope, int expected)
    {
        _bench.Settings["scope"] = scope;
        var (mine, watched) = (Host.AddPullRequest(12), Host.AddPullRequest(13));
        await _bench.PollAsync();
        Host.Comment(mine, "octocat", "一", "author");
        Host.Comment(watched, "octocat", "二", "subscribed");
        Host.NotifyOther("CheckSuite", "CI workflow run failed for main branch", "ci_activity");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Theory]
    [InlineData("all", 2)]
    [InlineData("only", 1)]
    [InlineData("except", 1)]
    public async Task Repos_CanBeChosen(string mode, int expected)
    {
        _bench.Settings["projects"] = mode;
        _bench.Settings["onlyProjects"] = _bench.Settings["exceptProjects"] = """["shop"]""";
        var (web, lab) = (Host.AddPullRequest(12), Host.AddPullRequest(13, repo: "lab/try"));
        await _bench.PollAsync();
        Host.Comment(web, "octocat", "一");
        Host.Comment(lab, "octocat", "二");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Fact]
    public async Task QuietRound_AsksOnce()
    {
        Host.Comment(Host.AddPullRequest(12), "octocat", "一");
        await _bench.PollAsync();
        var asked = new List<string>();
        Host.Intercept = r =>
        {
            asked.Add(r.Path);
            return null;
        };

        await _bench.PollAsync();

        Assert.Equal(["/notifications"], asked);
    }

    // GitHub 忙的時候會要求慢一點再查
    [Fact]
    public async Task LongerPollInterval_IsObeyed()
    {
        Host.PollInterval = 300;
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        var asked = 0;
        Host.Intercept = _ =>
        {
            asked++;
            return null;
        };

        for (var i = 0; i < 4; i++) Assert.Empty((await _bench.PollAsync()).Items);
        Assert.Equal(0, asked);
        Assert.Single((await _bench.PollAsync()).Items);
    }

    // 電腦的時鐘快了，後來被調回來。不能等時鐘追上才查
    [Fact]
    public void PollInterval_DoesNotFollowTheComputerClock()
    {
        var time = new ClockThatCanGoBack();
        using var session = new GitHubSession(new GitHubApi(new Uri("https://github.com"), FakeGitHub.Token, Host, time), new Me("ming", 1), time);
        Assert.False(session.IsTooSoon);

        session.WaitAtLeast(TimeSpan.FromMinutes(1));
        Assert.True(session.IsTooSoon);
        time.Advance(TimeSpan.FromMinutes(1));
        time.TurnedBack = TimeSpan.FromHours(1);
        Assert.False(session.IsTooSoon);
    }

    [Fact]
    public async Task ReadOnTheWeb_IsReadHere_ForTheWholePullRequest()
    {
        var (pr, other) = (Host.AddPullRequest(12), Host.AddPullRequest(13));
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(pr, "octocat", "二");
        Host.Comment(other, "octocat", "三");
        var sent = (await _bench.PollAsync()).Items.Where(i => i.OpenUri.AbsolutePath.EndsWith("/12")).Select(i => i.Id).ToList();
        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);

        Host.ReadOnTheWeb(Host.Threads[0]);
        Assert.Equal(sent, (await _bench.PollAsync()).ReadElsewhere);
        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);
    }

    // 讀過之後又有新留言：舊的算讀過，新的要通知
    [Fact]
    public async Task ReadThenNewComment_MarksOnlyTheOldOneRead()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        var old = Assert.Single((await _bench.PollAsync()).Items).Id;
        Host.ReadOnTheWeb(Host.Threads[0]);
        _bench.Time.Advance(TimeSpan.FromSeconds(10));
        Host.Comment(pr, "octocat", "二");

        var result = await _bench.PollAsync();

        Assert.Equal([old], result.ReadElsewhere);
        Assert.Equal("加上結帳頁\n二", Assert.Single(result.Items).Body);
    }

    // 沒讀的太多，只讀得到新的 250 筆時，比較舊的不能當成讀過
    [Fact]
    public async Task ThreadBeyondTheLastPage_IsNotTakenAsRead()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        await _bench.PollAsync();
        for (var i = 100; i < 400; i++) Host.Notify(Host.AddIssue(i, repo: "lab/try"), "subscribed");

        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);
    }

    // 時間軸上的事可能比收件匣那一筆的更新時間晚。收件匣裡還有它，就不能當成讀過
    [Fact]
    public async Task EventLaterThanTheInboxEntry_IsNotTakenAsRead()
    {
        _bench.Choose("comments");
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");
        _bench.Time.Advance(TimeSpan.FromMinutes(10));
        pr.Events.Add(new FakeEvent("N_1", "IssueComment", "hubot", Host.Now, "十分鐘後的留言"));
        Assert.Single((await _bench.PollAsync()).Items);

        Assert.Empty((await _bench.PollAsync()).ReadElsewhere);
    }

    [Fact]
    public async Task ManyEventsOnOnePullRequest_KeepsTheNewest()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        for (var i = 1; i <= 30; i++) Host.Comment(pr, "octocat", $"第 {i} 則");

        var result = await _bench.PollAsync();

        Assert.Equal((20, "加上結帳頁\n第 30 則"), (result.Items.Count, result.Items[^1].Body));
    }

    [Fact]
    public async Task TooManyAtOnce_KeepsTheNewest_AndLogsHowManyWereSkipped()
    {
        await _bench.PollAsync();
        for (var i = 1; i <= 230; i++) Host.Open(i, false, title: $"第 {i} 張");

        Assert.Equal(200, (await _bench.PollAsync()).Items.Count);
        Assert.Contains("一次有 230 則，只通知最新的 200 則", _bench.Logs);
    }

    [Fact]
    public async Task FailureHalfway_LosesNothing_AndRepeatsNothing()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        Host.Intercept = r => r.Path == "/graphql" ? throw new HttpRequestException("斷線") : null;
        await Assert.ThrowsAsync<PluginUnreachableException>(_bench.PollAsync);

        Host.Intercept = null;
        _bench.Restart();
        Assert.Single((await _bench.PollAsync()).Items);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Theory, InlineData(12), InlineData(-12)]
    public async Task ClockDifference_LosesNothing(int minutes)
    {
        Host.ClockAhead = TimeSpan.FromMinutes(minutes);
        var pr = Host.AddPullRequest(12);
        Host.Comment(pr, "octocat", "舊的");
        await _bench.PollAsync();
        for (var i = 0; i < 3; i++)
        {
            Host.Comment(pr, "octocat", $"新的 {i}");
            Assert.Single((await _bench.PollAsync()).Items);
        }
    }

    [Fact]
    public async Task TokenOfSomeoneElse_StartsOver()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "一");
        _bench.Restart();
        (Host.Login, Host.UserId) = ("lin", 9);

        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Comment(pr, "octocat", "二");
        Assert.Single((await _bench.PollAsync()).Items);
    }

    // 有人故意寫這種留言時，只有那一則受影響
    [Fact]
    public async Task StrangeText_DoesNotStopTheRest()
    {
        var pr = Host.AddPullRequest(12);
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", new string('[', 300_000));
        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(pr, "octocat", "正常的");

        var result = await _bench.PollAsync();

        Assert.Equal((2, "加上結帳頁\n正常的"), (result.Items.Count, result.Items[^1].Body));
    }

    [Fact]
    public async Task Progress_HasNoTitlesOrNames()
    {
        var pr = Host.AddPullRequest(12, title: "機密標題");
        await _bench.PollAsync();
        Host.Comment(pr, "octocat", "機密留言");
        await _bench.PollAsync();

        foreach (var secret in new[] { "機密", "\\u6A5F", "octocat", "ming", "shop", FakeGitHub.Token }) Assert.DoesNotContain(secret, _bench.Checkpoint!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_bench.Logs, l => l.Contains("機密"));
    }

    // 和真的電腦一樣：現在幾點可以被改掉，開機後經過多久不會變
    private sealed class ClockThatCanGoBack : FakeTimeProvider
    {
        public TimeSpan TurnedBack { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() - TurnedBack;

        public override long GetTimestamp() => base.GetUtcNow().Ticks;
    }
}
