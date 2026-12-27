using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.GitLab.Rules;

namespace DeskNotifier.Plugins.GitLab.Tests;

public class NotificationFactoryTests
{
    // 往外丟的話整輪查詢都失敗，重試又碰到同一則，連續幾次後主程式就停止插件，從此收不到通知
    [Fact]
    public void CommentThatCannotBeConverted_IsNotifiedWithoutIt()
    {
        var logs = new List<string>();
        var what = new Happening("note-345", Verb.Comment, new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero))
        {
            Author = new Person(2, "hua", "李小華"), ProjectId = 7, Item = new ItemRef(7, ItemKind.MergeRequest, 12), Subject = "加上結帳頁", Text = null!,
        };

        var item = NotificationFactory.Create(new Uri("https://gitlab.example.com/"), new Project(7, "shop/web", "Shop / Web", ["shop"]), what, logs.Add);

        Assert.Equal(("李小華 在 web!12 留言", "加上結帳頁"), (item.Title, item.Body));
        Assert.Null(item.Content);
        Assert.Single(logs);
    }
}
