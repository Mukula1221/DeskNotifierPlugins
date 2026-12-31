using System.Net;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Tests;

public class JiraPollerTests
{
    private readonly Bench _bench = new();

    private FakeJira Host => _bench.Host;

    private FakeUser Me => Host.Me;

    private FakeUser Hua => Host.Hua;

    private static IEnumerable<string> Titles(PollResult result) => result.Items.Select(i => i.Title);

    [Fact]
    public async Task FirstPoll_OnlyRemembersThePosition()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        Host.Comment(issue, Hua, "設定之前留的");
        Host.Move(issue, Hua, "進行中");

        Assert.Empty((await _bench.PollAsync()).Items);
        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Comment(issue, Hua, "設定之後留的");
        Assert.Single((await _bench.PollAsync()).Items);
    }

    // 自架版的縮圖外面包著連到原圖的連結，雲端版直接是下載的網址
    [Theory]
    [InlineData(Flavor.Old, "<p>畫面如下：</p><p><span class=\"image-wrap\"><a id=\"77_thumb\" href=\"https://jira.example.com/secure/attachment/77/77_a.png\"><img src=\"https://jira.example.com/secure/thumbnail/77/_thumb_77.png\" align=\"absmiddle\" /></a></span></p>")]
    [InlineData(Flavor.New, "<p>畫面如下：</p><p><img src=\"https://jira.example.com/secure/attachment/77/77_a.png\" /></p>")]
    [InlineData(Flavor.Cloud, "<p>畫面如下：</p><p><img src=\"/rest/api/3/attachment/content/77\" alt=\"\"></p>")]
    public async Task Images_AreTheAttachmentsOfTheIssue(Flavor flavor, string html)
    {
        var bench = new Bench(flavor);
        var issue = bench.Host.AddIssue("SHOP-1", assignee: bench.Host.Me);
        issue.Attachments.Add(new FakeAttachment("77", "登入 (1).png", "image/png", [1, 2, 3]));
        await bench.PollAsync();
        bench.Host.Comment(issue, bench.Host.Hua, "畫面如下：!a.png|thumbnail!", html);

        var item = Assert.Single((await bench.PollAsync()).Items);

        Assert.Equal("按鈕按不下去\n畫面如下： [圖片]", item.Body);
        Assert.Equal("畫面如下：\n\n![登入 (1).png](https://jira.example.com/secure/attachment/77/%E7%99%BB%E5%85%A5%20%281%29.png)", item.Content!.Text);
        Assert.Equal([1, 2, 3], await bench.LoadAsync(Assert.Single(item.Content.Media).Reference));
        Assert.Equal(new ContentAttachment("登入 (1).png", 3) { Reference = item.Content.Media[0].Reference }, Assert.Single(item.Content.Attachments));

        // 帳號密碼只送到使用者填的主機，不照 Jira 給的網址連
        Assert.All(bench.Host.Requests, r => Assert.Equal("jira.example.com", r.Address.Host));
    }

    // 表情符號也是圖片，不能每個都變成連結
    [Fact]
    public async Task OtherImages_AreNotLoaded()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        issue.Attachments.Add(new FakeAttachment("78", "log.txt", "text/plain", [1]));
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "好", "<p>好 <img class=\"emoticon\" src=\"https://jira.example.com/images/icons/emoticons/smile.png\" alt=\"\"> <img src=\"https://other.example/a.png\"> <img src=\"https://jira.example.com/secure/attachment/78/log.txt\"> <img src=\"https://jira.example.com/secure/attachment/99/gone.png\" alt=\"別張單的\"></p>");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("好 ![圖片](https://other.example/a.png) 別張單的", item.Content!.Text);
        Assert.Empty(item.Content.Media);
    }

    // 每則通知都列整張單的附件，不管是哪一種事。新的在前面
    [Fact]
    public async Task EveryNotification_ListsAllAttachmentsOfTheIssue()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        issue.Attachments.Add(new FakeAttachment("77", "舊的.txt", "text/plain", [1]));
        issue.Attachments.Add(new FakeAttachment("78", "新的.zip", "application/zip", [1, 2]));
        await _bench.PollAsync();
        Host.Change(issue, Hua, ("status", "1", "待辦", "3", "處理中"));
        var changed = Assert.Single((await _bench.PollAsync()).Items);
        Host.Comment(issue, Hua, "好");
        NotificationItem[] items = [changed, Assert.Single((await _bench.PollAsync()).Items)];

        Assert.All(items, i => Assert.Equal([("新的.zip", 2L), ("舊的.txt", 1L)], i.Content!.Attachments.Select(a => (a.Name, a.Size!.Value))));
        Assert.Equal([1, 2], await _bench.LoadAsync(items[0].Content!.Attachments[0].Reference!));
        Assert.Null(await _bench.LoadAsync("99|https://jira.example.com/secure/attachment/99/gone.png"));
        Assert.Null(await _bench.LoadAsync("別的插件的代號"));
    }

    // 主機後面多一條斜線的網址，路徑會變成兩條斜線開頭，當成相對網址的話就連到別的主機，帳號密碼跟著送過去
    [Theory]
    [InlineData("https://jira.example.com//evil.example/secure/attachment/77/a.txt")]
    [InlineData("https://jira.example.com//evil.example/a.txt")]
    [InlineData("https://jira.example.com/rest/api/2/myself")]
    [InlineData("https://jira.example.com/secure/attachment/78/a.txt")]
    [InlineData("https://jira.example.com/secure/attachment/77/../../../rest/api/2/myself")]
    [InlineData("/secure/attachment/77/a.txt")]
    public async Task Attachment_IsOnlyLoadedFromTheServerTheUserEntered(string address)
    {
        var issue = _bench.Host.AddIssue("SHOP-1");
        issue.Attachments.Add(new FakeAttachment("77", "a.txt", "text/plain", [1]));

        Assert.Null(await _bench.LoadAsync($"77|{address}"));

        Assert.All(_bench.Host.Requests, r => Assert.Equal("jira.example.com", r.Address.Host));
        Assert.DoesNotContain(_bench.Host.Requests, r => r.Path.Contains("/78/", StringComparison.Ordinal));
    }

    // Jira 的網址設定結尾多一條斜線時，給的下載網址就是這樣，一樣要抓得到
    [Fact]
    public async Task Attachment_IsLoaded_WhenTheBaseUrlEndsWithASlash()
    {
        var issue = _bench.Host.AddIssue("SHOP-1");
        issue.Attachments.Add(new FakeAttachment("77", "a.txt", "text/plain", [1]));

        Assert.Equal([1], await _bench.LoadAsync("77|http://jira-old.internal.example//secure/attachment/77/a.txt"));
    }

    [Fact]
    public async Task Images_InTheDescription_AreLoaded_WithAnApiTokenThatHasScopes()
    {
        var bench = new Bench(Flavor.Cloud, ["read:jira-user", "read:jira-work"]);
        await bench.PollAsync();
        var issue = bench.Host.Create("SHOP-2", bench.Host.Hua, assignee: bench.Host.Me, description: "畫面");
        issue.Attachments.Add(new FakeAttachment("77", "a.png", "image/png", [5]));
        issue.DescriptionHtml = "<p><img src=\"/rest/api/3/attachment/content/77\"></p>";

        var item = Assert.Single((await bench.PollAsync()).Items);

        Assert.Equal([5], await bench.LoadAsync(Assert.Single(item.Content!.Media).Reference));
        Assert.EndsWith("/attachment/content/77", bench.Host.Requests[^1].Path, StringComparison.Ordinal);
        Assert.Equal("api.atlassian.com", bench.Host.Requests[^1].Address.Host);
    }

    /// <summary>設計「通知的寫法」：每一種事的標題和內文，以及拿掉勾之後就不通知。</summary>
    [Theory]
    [InlineData("assigned", "王小華 把 SHOP-1 指派給你", "按鈕按不下去")]
    [InlineData("assigned:created", "王小華 把 SHOP-2 指派給你", "新的單\n點了沒反應")]
    [InlineData("mentioned", "王小華 在 SHOP-1 提到你", "按鈕按不下去\n李小明 看一下")]
    [InlineData("mentioned:created", "王小華 在 SHOP-2 提到你", "新的單\n[~ming.lee] 幫忙看")]
    [InlineData("comments", "王小華 在 SHOP-1 留言", "按鈕按不下去\n修好了")]
    [InlineData("status", "王小華 把 SHOP-1 改成「已完成」", "按鈕按不下去\n待辦 → 已完成")]
    [InlineData("status:resolution", "王小華 改了 SHOP-1 的解決結果", "按鈕按不下去\n無 → 完成")]
    [InlineData("priority", "王小華 改了 SHOP-1 的優先度、到期日", "按鈕按不下去\n優先度：中 → 高、到期日：無 → 2026-12-31")]
    [InlineData("reassigned", "王小華 把 SHOP-1 改指派給 王小華", "按鈕按不下去\n李小明 → 王小華")]
    [InlineData("reassigned:nobody", "王小華 拿掉了 SHOP-1 的負責人", "按鈕按不下去\n李小明 → 無")]
    [InlineData("version", "王小華 改了 SHOP-1 的修復版本", "按鈕按不下去\n加上 1.2")]
    [InlineData("version:several", "王小華 改了 SHOP-1 的修復版本", "按鈕按不下去\n拿掉 1.1、加上 1.2")]
    [InlineData("version:sprint", "王小華 改了 SHOP-1 的 Sprint", "按鈕按不下去\nSprint 1 → Sprint 2")]
    [InlineData("content", "王小華 改了 SHOP-1 的標題、描述", "按鈕按不下去\n標題：舊的 → 新的、描述：改過了")]
    [InlineData("attachment", "王小華 改了 SHOP-1 的附件", "按鈕按不下去\n加上 log.txt")]
    [InlineData("other:link", "王小華 改了 SHOP-1 的連結", "按鈕按不下去\n加上 對應的 PR")]
    [InlineData("other", "王小華 改了 SHOP-1 的標籤、客戶編號", "按鈕按不下去\n標籤：無 → 急、客戶編號：A → B")]
    public async Task EachTopic_IsWrittenAsDesigned_AndCanBeTurnedOff(string scenario, string title, string body)
    {
        var topic = scenario.Split(':')[0];
        foreach (var isOn in new[] { true, false })
        {
            var bench = new Bench();
            var (host, me, hua) = (bench.Host, bench.Host.Me, bench.Host.Hua);
            bench.Choose(isOn ? [topic] : [.. new[] { "assigned", "mentioned", "comments", "status", "priority", "reassigned", "version", "content", "attachment", "other" }.Where(t => t != topic)]);
            var issue = host.AddIssue("SHOP-1", assignee: scenario == "assigned" ? null : me, reporter: topic == "reassigned" ? me : null);
            await bench.PollAsync();

            switch (scenario)
            {
                case "assigned": host.Assign(issue, hua, me); break;
                case "assigned:created": host.Create("SHOP-2", hua, assignee: me, description: "點了沒反應"); break;
                case "mentioned": host.Comment(issue, hua, "[~ming.lee] 看一下", "<p><a class=\"user-hover\" href=\"/x\">李小明</a> 看一下</p>"); break;
                case "mentioned:created": host.Create("SHOP-2", hua, description: "[~ming.lee] 幫忙看"); break;
                case "comments": host.Comment(issue, hua, "*修好了*", "<p><b>修好了</b></p>"); break;
                case "status": host.Move(issue, hua, "已完成"); break;
                case "status:resolution": host.Change(issue, hua, ("resolution", null, null, "1", "完成")); break;
                case "priority": host.Change(issue, hua, ("priority", "3", "中", "2", "高"), ("duedate", null, null, "2026-12-31", "2026-12-31 00:00:00.0")); break;
                case "reassigned": host.Assign(issue, hua, hua); break;
                case "reassigned:nobody": host.Assign(issue, hua, null); break;
                case "version": host.Change(issue, hua, ("Fix Version", null, null, "10", "1.2")); break;
                case "version:several": host.Change(issue, hua, ("Fix Version", "9", "1.1", null, null), ("Fix Version", null, null, "10", "1.2")); break;
                case "other:link": host.Change(issue, hua, ("RemoteIssueLink", null, null, "5", "對應的 PR")); break;
                case "version:sprint": host.Change(issue, hua, ("Sprint", "1", "Sprint 1", "2", "Sprint 2")); break;
                case "content": host.Change(issue, hua, ("summary", null, "舊的", null, "新的"), ("description", null, "很長的說明", null, "更長的說明")); break;
                case "attachment": host.Change(issue, hua, ("Attachment", null, null, "77", "log.txt")); break;
                case "other": host.Change(issue, hua, ("labels", null, "", null, "急"), ("客戶編號", null, "A", null, "B")); break;
            }

            var result = await bench.PollAsync();
            if (!isOn)
            {
                Assert.Empty(result.Items);
                continue;
            }

            var item = Assert.Single(result.Items);
            Assert.Equal((title, body), (item.Title, item.Body));
            Assert.StartsWith("https://jira.example.com/browse/SHOP-", item.OpenUri.AbsoluteUri, StringComparison.Ordinal);
            Assert.Equal("則", item.Kind.Unit);
        }
    }

    [Theory, InlineData(Flavor.Old), InlineData(Flavor.New), InlineData(Flavor.Cloud)]
    public async Task EveryKindOfJira_BehavesTheSame(Flavor flavor)
    {
        var bench = new Bench(flavor);
        var (host, me, hua) = (bench.Host, bench.Host.Me, bench.Host.Hua);
        var (mine, others) = (host.AddIssue("SHOP-1", assignee: me), host.AddIssue("SHOP-2"));
        await bench.PollAsync();
        host.Move(mine, hua, "已完成");
        bench.Time.Advance(TimeSpan.FromSeconds(1));
        host.Comment(others, hua, $"{host.MentionOf(me)} 看一下", "<p>李小明 看一下</p>");
        bench.Time.Advance(TimeSpan.FromSeconds(1));
        host.Assign(host.AddIssue("SHOP-3"), hua, me);

        var result = await bench.PollAsync();

        Assert.Equal(["王小華 把 SHOP-1 改成「已完成」", "王小華 在 SHOP-2 提到你", "王小華 把 SHOP-3 指派給你"], Titles(result));
        Assert.Empty((await bench.PollAsync()).Items);
    }

    [Fact]
    public async Task Content_ListsTheChangesAndTheWholeComment()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Change(issue, Hua, ("status", "1", "待辦", "2", "已完成"), ("priority", "3", "*中*", "2", "高"));
        Host.Comment(issue, Hua, "h1. 結果", "<h1>結果</h1><ul><li>一</li><li><b>二</b></li></ul>");

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("王小華 把 SHOP-1 改成「已完成」", item.Title);
        Assert.Equal("按鈕按不下去\n結果 一 二", item.Body.Replace("- ", ""));
        Assert.Equal(ContentFormat.Markdown, item.Content!.Format);
        Assert.StartsWith("- **狀態**：待辦 → 已完成\n- **優先度**：\\*中\\* → 高\n\n# 結果", item.Content.Text, StringComparison.Ordinal);
        Assert.Contains("**二**", item.Content.Text);
        Assert.Contains("focusedCommentId", item.OpenUri.Query);
    }

    [Theory]
    [InlineData("assignee", "SHOP-1")]
    [InlineData("reporter", "SHOP-2")]
    [InlineData("watcher", "SHOP-3")]
    public async Task Roles_DecideWhichIssues(string role, string expected)
    {
        _bench.Settings["roles"] = $"""["{role}"]""";
        var issues = new[] { Host.AddIssue("SHOP-1", assignee: Me), Host.AddIssue("SHOP-2", reporter: Me), Host.AddIssue("SHOP-3", iWatch: true), Host.AddIssue("SHOP-4") };
        await _bench.PollAsync();
        foreach (var issue in issues) Host.Comment(issue, Hua, "一");

        Assert.Equal([$"王小華 在 {expected} 留言"], Titles(await _bench.PollAsync()));
    }

    // 「指派給我」和「提到我」不看「哪些單」
    [Fact]
    public async Task AssignedAndMentioned_IgnoreTheRoles()
    {
        _bench.Settings["roles"] = "[]";
        var (one, two) = (Host.AddIssue("SHOP-1"), Host.AddIssue("SHOP-2"));
        await _bench.PollAsync();
        Host.Assign(one, Hua, Me);
        _bench.Time.Advance(TimeSpan.FromSeconds(1));
        Host.Comment(two, Hua, "[~MING.LEE] 看一下 [~ming.lee]");
        Host.Comment(two, Hua, "[~ming.lee2] 看一下");

        Assert.Equal(["王小華 把 SHOP-1 指派給你", "王小華 在 SHOP-2 提到你"], Titles(await _bench.PollAsync()));
    }

    [Theory]
    [InlineData("all", 2)]
    [InlineData("only", 1)]
    [InlineData("except", 1)]
    public async Task Projects_CanBeChosen(string mode, int expected)
    {
        _bench.Settings["projects"] = mode;
        _bench.Settings["onlyProjects"] = _bench.Settings["exceptProjects"] = """["SHOP"]""";
        var (shop, lab) = (Host.AddIssue("SHOP-1", assignee: Me), Host.AddIssue("LAB-1", assignee: Me));
        await _bench.PollAsync();
        Host.Comment(shop, Hua, "一");
        Host.Comment(lab, Hua, "二");

        Assert.Equal(expected, (await _bench.PollAsync()).Items.Count);
    }

    [Fact]
    public async Task SamePerson_ChangingSeveralFields_IsOneNotification()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Change(issue, Hua, ("priority", "3", "中", "2", "高"));
        _bench.Time.Advance(TimeSpan.FromSeconds(20));
        Host.Move(issue, Hua, "進行中");
        _bench.Time.Advance(TimeSpan.FromSeconds(20));
        Host.Change(issue, Hua, ("priority", "2", "高", "1", "最高"));

        var item = Assert.Single((await _bench.PollAsync()).Items);

        Assert.Equal("王小華 把 SHOP-1 改成「進行中」", item.Title);
        Assert.Equal("- **優先度**：中 → 最高\n- **狀態**：待辦 → 進行中", item.Content!.Text);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task ChangedAndChangedBack_IsNotSent()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Change(issue, Hua, ("priority", "3", "中", "2", "高"));
        Host.Change(issue, Hua, ("priority", "2", "高", "3", "中"));

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task MovingAndCommentingTogether_IsOne_ButALaterCommentIsAnother()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Move(issue, Hua, "已完成");
        Host.Comment(issue, Hua, "改好了");
        _bench.Time.Advance(TimeSpan.FromSeconds(30));
        Host.Comment(issue, Hua, "再補一句");

        var result = await _bench.PollAsync();

        Assert.Equal([("王小華 把 SHOP-1 改成「已完成」", "按鈕按不下去\n改好了"), ("王小華 在 SHOP-1 留言", "按鈕按不下去\n再補一句")], result.Items.Select(i => (i.Title, i.Body)));
    }

    // 看板上拖拉排序，一次可能動到很多張單
    [Fact]
    public async Task Rank_IsNeverSent()
    {
        _bench.Choose("other", "status");
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Change(issue, Hua, ("Rank", null, "", null, "Ranked higher"));

        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task OwnActions_AreNotSent_AndMarkTheEarlierOnesRead()
    {
        var (issue, other) = (Host.AddIssue("SHOP-1", assignee: Me), Host.AddIssue("SHOP-2", assignee: Me));
        await _bench.PollAsync();
        var asked = Host.Comment(issue, Hua, "這樣可以嗎");
        Host.Comment(other, Hua, "另一張單");
        await _bench.PollAsync();

        Host.Comment(issue, Me, "可以");
        var result = await _bench.PollAsync();

        Assert.Empty(result.Items);
        Assert.Equal([$"m{asked.Id}"], result.ReadElsewhere);

        // 同一輪裡已經回覆的，不用再跳
        Host.Comment(issue, Hua, "那這樣呢");
        _bench.Time.Advance(TimeSpan.FromSeconds(10));
        Host.Move(issue, Me, "已完成");
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Fact]
    public async Task DeletedAccount_IsSomeone()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Change(issue, null, ("status", "1", "待辦", "2", "已完成"));

        Assert.Equal(["有人 把 SHOP-1 改成「已完成」"], Titles(await _bench.PollAsync()));
    }

    [Fact]
    public async Task QuietRound_AsksOnce_AndUnchangedIssuesAreNotReadAgain()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "一");
        await _bench.PollAsync();
        await _bench.PollAsync();

        var asked = new List<string>();
        Host.Intercept = r =>
        {
            asked.Add(r.Path);
            return null;
        };
        await _bench.PollAsync();

        // 還在重疊的 5 分鐘裡，搜尋得到，但是更新時間沒變，不用再查內容
        Assert.Equal(["/rest/api/2/search"], asked);
    }

    [Fact]
    public async Task WatchingTurnedOff_SearchesWithoutIt()
    {
        Host.IsWatchingOff = true;
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "一");

        Assert.Single((await _bench.PollAsync()).Items);
        Assert.Contains("這台 Jira 不能用「我關注的」找單，改用其他條件", _bench.Logs);
    }

    [Fact]
    public async Task IssueThatFailsOnce_IsAskedAgain()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "一");
        var failures = 0;
        Host.Intercept = r => r.Path.Contains("/issue/") && failures++ == 0 ? FakeHost.Reply(HttpStatusCode.InternalServerError) : null;

        Assert.Equal(["王小華 在 SHOP-1 留言"], Titles(await _bench.PollAsync()));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task IssueThatCannotBeRead_DoesNotStopTheRest(bool isHuge)
    {
        var (bad, good) = (Host.AddIssue("SHOP-1", assignee: Me), Host.AddIssue("SHOP-2", assignee: Me));
        await _bench.PollAsync();
        (bad.IsHuge, bad.Answers) = (isHuge, HttpStatusCode.InternalServerError);
        Host.Comment(bad, Hua, "一");
        Host.Comment(good, Hua, "二");

        Assert.Equal(["王小華 在 SHOP-2 留言"], Titles(await _bench.PollAsync()));
        Assert.Contains($"單 {bad.Id} 的內容查不到，這次跳過", _bench.Logs);
    }

    [Fact]
    public async Task FailureHalfway_LosesNothing_AndRepeatsNothing()
    {
        var (one, two) = (Host.AddIssue("SHOP-1", assignee: Me), Host.AddIssue("SHOP-2", assignee: Me));
        await _bench.PollAsync();
        Host.Comment(one, Hua, "一");
        Host.Comment(two, Hua, "二");
        Host.Intercept = r => r.Path == $"/rest/api/2/issue/{two.Id}" ? FakeHost.Reply(HttpStatusCode.BadGateway) : null;
        await Assert.ThrowsAsync<PluginUnreachableException>(_bench.PollAsync);

        Host.Intercept = null;
        Assert.Equal(2, (await _bench.PollAsync()).Items.Count);
        Assert.Empty((await _bench.PollAsync()).Items);
    }

    [Theory, InlineData(12), InlineData(-12)]
    public async Task ClockDifference_LosesNothing(int minutes)
    {
        Host.ClockAhead = TimeSpan.FromMinutes(minutes);
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        Host.Comment(issue, Hua, "舊的");
        await _bench.PollAsync();
        for (var i = 0; i < 3; i++)
        {
            Host.Comment(issue, Hua, $"新的 {i}");
            Assert.Single((await _bench.PollAsync()).Items);
        }
    }

    [Fact]
    public async Task LongOffline_IsCaughtUp_OldestFirst()
    {
        var issues = Enumerable.Range(1, 5).Select(i => Host.AddIssue($"SHOP-{i}", assignee: Me)).ToList();
        await _bench.PollAsync();
        _bench.Restart();
        for (var i = 0; i < 20; i++)
        {
            Host.Comment(issues[i % 5], Hua, $"第 {i} 則");
            _bench.Time.Advance(TimeSpan.FromMinutes(30));
        }

        var result = await _bench.PollAsync();

        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"按鈕按不下去\n第 {i} 則"), result.Items.Select(i => i.Body));
    }

    [Fact]
    public async Task TooManyAtOnce_KeepsTheNewest_AndLogsHowManyWereSkipped()
    {
        var issues = Enumerable.Range(1, 210).Select(i => Host.AddIssue($"SHOP-{i}", assignee: Me)).ToList();
        await _bench.PollAsync();
        foreach (var issue in issues)
        {
            Host.Comment(issue, Hua, issue.Key);
            _bench.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var result = await _bench.PollAsync();

        Assert.Equal((200, "按鈕按不下去\nSHOP-210"), (result.Items.Count, result.Items[^1].Body));
        Assert.Contains("更新過的單太多，只看最近的 200 張", _bench.Logs);
    }

    [Fact]
    public async Task AccountOfSomeoneElse_StartsOver()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        _bench.Restart();
        Host.Comment(issue, Hua, "一");
        Host.Me = new FakeUser("lin", "lin", "林小美");
        _bench.Settings["account"] = "lin";
        issue.Assignee = Host.Me;

        Assert.Empty((await _bench.PollAsync()).Items);
        Host.Comment(issue, Hua, "二");
        Assert.Single((await _bench.PollAsync()).Items);
    }

    // 有人故意寫這種留言時，只有那一則受影響
    [Fact]
    public async Task StrangeText_DoesNotStopTheRest()
    {
        var issue = Host.AddIssue("SHOP-1", assignee: Me);
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "包很多層", string.Concat(Enumerable.Repeat("<blockquote>", 5000)));
        _bench.Time.Advance(TimeSpan.FromSeconds(6));
        Host.Comment(issue, Hua, "很長", $"<p>{new string('[', 400_000)}</p>");
        _bench.Time.Advance(TimeSpan.FromSeconds(6));
        Host.Comment(issue, Hua, "正常的");

        var result = await _bench.PollAsync();

        Assert.Equal(3, result.Items.Count);
        Assert.Equal("按鈕按不下去\n包很多層", result.Items[0].Body);
        Assert.Equal("按鈕按不下去\n正常的", result.Items[^1].Body);
    }

    [Fact]
    public async Task Progress_HasNoTitlesOrNames()
    {
        var issue = Host.AddIssue("SHOP-1", summary: "機密標題", assignee: Me);
        await _bench.PollAsync();
        Host.Comment(issue, Hua, "機密留言");
        await _bench.PollAsync();

        foreach (var secret in new[] { "機密", "\\u6A5F", "hua", "ming", "SHOP", FakeJira.Password }) Assert.DoesNotContain(secret, _bench.Checkpoint!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_bench.Logs, l => l.Contains("機密") || l.Contains("SHOP"));
    }
}
