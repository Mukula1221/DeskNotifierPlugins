using DeskNotifier.Plugins.GitHub.Rules;

namespace DeskNotifier.Plugins.GitHub.Tests;

public class NotificationFactoryTests
{
    // 往外丟的話整輪查詢都失敗，重試又碰到同一則，連續幾次後主程式就停止插件，從此收不到通知
    [Fact]
    public void CommentThatCannotBeConverted_IsNotifiedWithoutIt()
    {
        var logs = new List<string>();
        var what = new Happening("comment-1", GitHubTopic.Comments, "octocat 在 web#12 留言", new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero), "/shop/web/pull/12")
        {
            Subject = "加上結帳頁", Text = null!,
        };

        var item = NotificationFactory.Create(new Uri("https://github.com/"), what, (address, _) => new(address), logs.Add);

        Assert.Equal(("octocat 在 web#12 留言", "加上結帳頁"), (item.Title, item.Body));
        Assert.Null(item.Content);
        Assert.Single(logs);
    }

    /// <summary>「可安裝插件」小視窗的範例要和真的通知一樣。</summary>
    [Fact]
    public async Task PreviewSamples_LookLikeRealNotifications()
    {
        var bench = new Bench();
        bench.Host.Login = "carol";
        var login = bench.Host.AddPullRequest(128, "登入逾時後回到原本的頁面");
        var export = bench.Host.AddPullRequest(131, "匯出報表");
        await bench.PollAsync();

        bench.Host.Happen(login, "ReviewRequestedEvent", "alice", "review_requested", target: "carol");
        var review = Assert.Single((await bench.PollAsync()).Items);
        bench.Host.Comment(export, "bob", "@carol 檔名加上日期可以嗎？", "mention");
        var mention = Assert.Single((await bench.PollAsync()).Items);
        bench.Host.NotifyOther("CheckSuite", "CI workflow run failed for main branch", "ci_activity");
        var actions = Assert.Single((await bench.PollAsync()).Items);

        Assert.Equal([PreviewSamples.LineOf(review), PreviewSamples.LineOf(mention), PreviewSamples.LineOf(actions)], PreviewSamples.Of("GitHub"));
    }
}
