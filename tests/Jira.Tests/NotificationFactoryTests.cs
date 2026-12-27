using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.Plugins.Jira.Rules;

namespace DeskNotifier.Plugins.Jira.Tests;

public class NotificationFactoryTests
{
    // 往外丟的話整輪查詢都失敗，重試又碰到同一則，連續幾次後主程式就停止插件，從此收不到通知
    [Fact]
    public void CommentThatCannotBeConverted_ShowsTheOriginalText()
    {
        var logs = new List<string>();
        var at = new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero);
        var (me, hua) = (new JiraUser("ming", "ming", "李小明"), new JiraUser("hua", "hua", "王小華"));
        var comment = new Comment("501", hua, at, "原本的 *文字*", Html: null!);
        var issue = new Issue("1", "SHOP-1", "按鈕按不下去", "SHOP", hua, hua, me, IsWatching: false, at, "", "", [comment], []);

        var item = NotificationFactory.Create(
            issue, new Happening("501", hua, at, IsCreation: false, [], comment), [JiraTopic.Comments], me, _ => new Uri("https://jira.example.com/browse/SHOP-1"), logs.Add);

        Assert.Equal(("王小華 在 SHOP-1 留言", "按鈕按不下去\n原本的 *文字*"), (item.Title, item.Body));
        Assert.Equal(@"原本的 \*文字\*", item.Content!.Text);
        Assert.Single(logs);
    }
}
