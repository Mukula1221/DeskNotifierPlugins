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

        var item = NotificationFactory.Create(new Uri("https://github.com/"), what, logs.Add);

        Assert.Equal(("octocat 在 web#12 留言", "加上結帳頁"), (item.Title, item.Body));
        Assert.Null(item.Content);
        Assert.Single(logs);
    }
}
