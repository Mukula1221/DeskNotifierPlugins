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
            issue, new Happening("501", hua, at, IsCreation: false, [], comment), [JiraTopic.Comments], me, _ => new Uri("https://jira.example.com/browse/SHOP-1"), new Attachments(issue, new Uri("https://jira.example.com/")), logs.Add);

        Assert.Equal(("王小華 在 SHOP-1 留言", "按鈕按不下去\n原本的 *文字*"), (item.Title, item.Body));
        Assert.Equal(@"原本的 \*文字\*", item.Content!.Text);
        Assert.Single(logs);
    }

    /// <summary>「可安裝插件」小視窗的範例要和真的通知一樣。</summary>
    [Fact]
    public void PreviewSamples_LookLikeRealNotifications()
    {
        var at = new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero);
        var (me, ming, hua) = (new JiraUser("carol", "carol", "李大同"), new JiraUser("ming", "ming", "王小明"), new JiraUser("hua", "hua", "陳小華"));
        var comment = new Comment("501", hua, at, "我的手機也會", "<p>我的手機也會</p>");
        var issue = new Issue("1", "WEB-12", "登入頁在手機上按不到按鈕", "WEB", ming, ming, me, IsWatching: false, at, "", "", [comment], []);
        var assigned = new Happening("1", ming, at, IsCreation: false, [new FieldChange("assignee", "", "", me.Id, me.DisplayName)], null);

        (string, string) LineOf(Happening what, JiraTopic topic) =>
            PreviewSamples.LineOf(NotificationFactory.Create(issue, what, [topic], me, _ => new Uri("https://jira.example.com/browse/WEB-12"), new Attachments(issue, new Uri("https://jira.example.com/")), _ => { }));

        Assert.Equal([LineOf(assigned, JiraTopic.Assigned), LineOf(new Happening("501", hua, at, IsCreation: false, [], comment), JiraTopic.Comments)], PreviewSamples.Of("Jira"));
    }
}
