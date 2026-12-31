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

        var item = NotificationFactory.Create(new Uri("https://gitlab.example.com/"), new Project(7, "shop/web", "Shop / Web", ["shop"]), what, (address, _) => new(address), logs.Add);

        Assert.Equal(("李小華 在 web!12 留言", "加上結帳頁"), (item.Title, item.Body));
        Assert.Null(item.Content);
        Assert.Single(logs);
    }

    /// <summary>「可安裝插件」小視窗的範例要和真的通知一樣。</summary>
    [Fact]
    public void PreviewSamples_LookLikeRealNotifications()
    {
        var at = new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero);
        var web = new Project(7, "shop/web", "Shop / 官網", ["shop"]);
        var (ming, hua) = (new Person(2, "ming", "王小明"), new Person(3, "hua", "陳小華"));
        Happening[] happenings =
        [
            new("todo-1", Verb.AskReview, at) { Author = ming, ProjectId = 7, Item = new ItemRef(7, ItemKind.MergeRequest, 42), Subject = "登入逾時後回到原本的頁面" },
            new("note-2", Verb.Comment, at) { Author = hua, ProjectId = 7, Item = new ItemRef(7, ItemKind.Issue, 17), Subject = "手機版選單", Text = "我這邊也重現了" },
            new("pipeline-3-failed", Verb.PipelineFailed, at) { ProjectId = 7, PipelineId = 3, Subject = "分支 main", Branch = "main" },
        ];

        var lines = happenings.Select(what => PreviewSamples.LineOf(NotificationFactory.Create(new Uri("https://gitlab.example.com/"), web, what, (address, _) => new(address), _ => { })));

        Assert.Equal(lines, PreviewSamples.Of("GitLab"));
    }
}
