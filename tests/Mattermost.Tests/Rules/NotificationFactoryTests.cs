using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Tests.Rules;

public class NotificationFactoryTests
{
    private static readonly Channel Room = new("c1", "t1", "O", "test-env", "測試環境", 0);
    private static readonly Uri Link = new("https://chat.example.com/team-a/pl/p1");

    private static Post PostOf(
        string message = "你好", bool hasFiles = false, string type = "", IReadOnlyList<PostAttachment>? attachments = null, IReadOnlyList<PostFile>? files = null) =>
        new("p1", "c1", "", "u2", message, type, 1_765_100_000_000, hasFiles, false, false, "", attachments ?? [], files ?? []);

    private static NotificationItem Create(Post post, MessageCategory category = MessageCategory.Mention, bool isCatchUp = false) =>
        NotificationFactory.Create(post, Room, category, "小明", Link, isCatchUp);

    [Theory]
    [InlineData("Direct", "小明 私訊你", "私訊")]
    [InlineData("Group", "小明 在群組私訊", "私訊")]
    [InlineData("Mention", "小明 在 測試環境 提到你", "提到你")]
    [InlineData("ThreadReply", "小明 在 測試環境 回覆討論串", "討論串回覆")]
    [InlineData("WatchedChannel", "小明 在 測試環境", "頻道訊息")]
    public void Title_ForEachCategory_IsExactText(string category, string title, string kindName)
    {
        var item = Create(PostOf(), Enum.Parse<MessageCategory>(category));

        Assert.Equal(title, item.Title);
        Assert.Equal(new NotificationKind("則", kindName), item.Kind);
    }

    [Fact] public void Item_CarriesIdBodyTimeAndLink()
    {
        var item = Create(PostOf("  開會了\n請看  "));

        Assert.Equal("p1", item.Id);
        Assert.Equal("開會了\n請看", item.Body);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_765_100_000_000), item.Time);
        Assert.Equal(Link, item.OpenUri);
    }

    // 系統通知和清單那一行是純文字，Markdown 的符號拿掉。閱讀畫面的 Content 照樣是 Markdown
    [Fact] public void Body_IsPlainText_ContentStaysMarkdown()
    {
        var item = Create(PostOf("**今天 3 點** 改到 [會議室 B](https://example.com/b) :smile:"));

        Assert.Equal("今天 3 點 改到 會議室 B 😄", item.Body);
        Assert.Equal("**今天 3 點** 改到 [會議室 B](https://example.com/b) :smile:", item.Content!.Text);
    }

    [Fact] public void CardBody_IsPlainTextToo() =>
        Assert.Equal("部署 成功", Create(PostOf("", attachments: [new PostAttachment("", "部署 **成功**", "", [])])).Body);

    [Fact] public void OnlyMarks_BodySaysSentAMessage() => Assert.Equal("傳了一則訊息", Create(PostOf("```\n```")).Body);

    [Fact] public void FilesOnly_BodySaysSentFiles() => Assert.Equal("傳了檔案", Create(PostOf("", hasFiles: true)).Body);

    [Fact] public void WhitespaceWithFiles_BodySaysSentFiles() => Assert.Equal("傳了檔案", Create(PostOf("  \n", hasFiles: true)).Body);

    [Fact] public void AttachmentOnly_BodyUsesFallbackThenPretextThenText()
    {
        var all = new PostAttachment("備援", "前言", "內文", []);
        var noFallback = new PostAttachment(" ", "前言", "內文", []);
        var onlyText = new PostAttachment("", "", "內文", []);

        Assert.Equal("備援", Create(PostOf("", attachments: [all])).Body);
        Assert.Equal("前言", Create(PostOf("", attachments: [noFallback])).Body);
        Assert.Equal("內文", Create(PostOf("", attachments: [onlyText])).Body);
    }

    [Fact] public void AttachmentOnly_OnlyLooksAtFirstAttachment()
    {
        var empty = new PostAttachment("", "", "", [new("", "欄位值")]);
        var second = new PostAttachment("第二張", "", "", []);

        Assert.Equal("傳了一則訊息", Create(PostOf("", attachments: [empty, second])).Body);
    }

    [Fact] public void FilesWinOverAttachments() =>
        Assert.Equal("傳了檔案", Create(PostOf("", hasFiles: true, attachments: [new PostAttachment("備援", "", "", [])])).Body);

    [Fact] public void NoTextNoFilesNoAttachment_BodySaysSentAMessage()
    {
        Assert.Equal("傳了一則訊息", Create(PostOf("")).Body);
        Assert.Equal("傳了一則訊息", Create(PostOf(" ", attachments: [new PostAttachment("", " ", "", [])])).Body);
    }

    [Fact] public void AddedToChannel_UsesMentionTitleAndMessageText()
    {
        var item = Create(PostOf("某某把你加進頻道", type: "system_add_to_channel"), MessageCategory.Mention);

        Assert.Equal("小明 在 測試環境 提到你", item.Title);
        Assert.Equal("某某把你加進頻道", item.Body);
    }

    [Fact] public void Live_HoldsThreeSeconds_CatchUp_DoesNot()
    {
        var live = Create(PostOf(), isCatchUp: false);
        var catchUp = Create(PostOf(), isCatchUp: true);

        Assert.Equal(TimeSpan.FromSeconds(3), live.HoldFor);
        Assert.False(live.IsCatchUp);
        Assert.Equal(TimeSpan.Zero, catchUp.HoldFor);
        Assert.True(catchUp.IsCatchUp);
    }

    [Fact] public void SenderName_FallsBackInOrder()
    {
        Assert.Equal("王 小明", NotificationFactory.SenderName(new User("u", "ming", "王", "小明", "明明"), "@fb"));
        Assert.Equal("小明", NotificationFactory.SenderName(new User("u", "ming", "小明", "", "明明"), "@fb"));
        Assert.Equal("明明", NotificationFactory.SenderName(new User("u", "ming", "", "", "明明"), "@fb"));
        Assert.Equal("ming", NotificationFactory.SenderName(new User("u", "ming", "", "", ""), "@fb"));
        Assert.Equal("@fb", NotificationFactory.SenderName(null, "@fb"));
        Assert.Equal("有人", NotificationFactory.SenderName(null, null));
        Assert.Equal("有人", NotificationFactory.SenderName(null, "  "));
    }

    [Fact] public void OpenUri_IsPermalink() =>
        Assert.Equal(new Uri("https://chat.example.com/team-a/pl/p1"), NotificationFactory.OpenUri(new Uri("https://chat.example.com/"), "team-a", "p1"));

    [Fact] public void OpenUri_KeepsServerSubPathAndDropsQuery() =>
        Assert.Equal(new Uri("https://chat.example.com/mm/team-a/pl/p1"), NotificationFactory.OpenUri(new Uri("https://chat.example.com/mm?x=1"), "team-a", "p1"));

    [Fact] public void Content_IsTheMessage_AsMarkdown()
    {
        var content = Assert.IsType<MessageContent>(Create(PostOf("**請看** 測試環境\n第二行")).Content);

        Assert.Equal("**請看** 測試環境\n第二行", content.Text);
        Assert.Equal(ContentFormat.Markdown, content.Format);
        Assert.Empty(content.Attachments);
        Assert.False(content.IsTruncated);
    }

    [Fact] public void Content_OnlyFiles_ListsTheirNamesAndSizes()
    {
        var item = Create(PostOf("", hasFiles: true, files: [new("報表.xlsx", 2048), new("照片.png", null)]));

        var content = Assert.IsType<MessageContent>(item.Content);
        Assert.Equal("", content.Text);
        Assert.Equal([new ContentAttachment("報表.xlsx", 2048), new ContentAttachment("照片.png", null)], content.Attachments);
        Assert.Equal("傳了檔案", item.Body);
    }

    // 圖片和影片放在文字下面，不再列在附件。其他檔案照舊，但是可以下載
    [Fact] public void Content_ImagesAndVideos_AreShownBelowTheText()
    {
        PostFile[] files =
        [
            new("登入[1].png", 100) { Id = "f1", MimeType = "image/png" }, new("報表.xlsx", 2048) { Id = "f2", MimeType = "application/xlsx" },
            new("圖.svg", 10) { Id = "f3", MimeType = "image/svg+xml" }, new("操作.mp4", 200) { Id = "f4", MimeType = "video/mp4" },
        ];

        var item = NotificationFactory.Create(PostOf("畫面如下", hasFiles: true, files: files), Room, MessageCategory.Mention, "小明", Link, false, AddressOf);

        Assert.Equal("畫面如下", item.Body);
        Assert.Equal("畫面如下\n\n![登入\\[1\\].png](https://chat.example.com/api/v4/files/f1)\n\n![操作.mp4](https://chat.example.com/api/v4/files/f4)", item.Content!.Text);
        Assert.Equal([("報表.xlsx", "f2"), ("圖.svg", "f3")], item.Content.Attachments.Select(a => (a.Name, a.Reference!)));
        Assert.Equal(
            [
                new ContentMedia("https://chat.example.com/api/v4/files/f1", "f1", "登入[1].png", ContentMediaKind.Image),
                new ContentMedia("https://chat.example.com/api/v4/files/f4", "f4", "操作.mp4", ContentMediaKind.Video),
            ], item.Content.Media);
    }

    // 主程式只顯示前 10 個，後面的要看得到檔名
    [Fact] public void Content_ManyImages_TheRestAreListedAsFiles()
    {
        var files = Enumerable.Range(1, 12).Select(i => new PostFile($"{i}.png", 1) { Id = $"f{i}", MimeType = "image/png" }).ToList();

        var content = NotificationFactory.Create(PostOf("", hasFiles: true, files: files), Room, MessageCategory.Mention, "小明", Link, false, AddressOf).Content!;

        Assert.Equal(10, content.Media.Count);
        Assert.Equal(["11.png", "12.png"], content.Attachments.Select(a => a.Name));
    }

    private static Uri AddressOf(PostFile file) => new($"https://chat.example.com/api/v4/files/{file.Id}");

    [Fact] public void Content_OnlyCards_HasPretextTitleTextAndFields()
    {
        var card = new PostAttachment("fb", "部署通知", "版本 1.2 已經上線", [new("環境", "測試"), new("", "沒有名稱的值")]) { Title = "部署完成" };

        var content = Assert.IsType<MessageContent>(Create(PostOf("", attachments: [card])).Content);

        Assert.Equal("部署通知\n\n**部署完成**\n\n版本 1.2 已經上線\n\n**環境**：測試\n沒有名稱的值", content.Text);
    }

    [Fact] public void Content_MessageAndCards_CardsComeAfterABlankLine()
    {
        var first = new PostAttachment("", "", "第一張", []);
        var empty = new PostAttachment("只有替代文字", "", "", []);
        var second = new PostAttachment("", "", "第二張", []) { Title = "標題" };

        var content = Assert.IsType<MessageContent>(Create(PostOf("訊息", attachments: [first, empty, second])).Content);

        Assert.Equal("訊息\n\n第一張\n\n**標題**\n\n第二張", content.Text);
    }

    [Fact] public void Content_AtMost20Cards()
    {
        var cards = Enumerable.Range(1, 25).Select(i => new PostAttachment("", "", $"卡片 {i}", [])).ToList();

        var content = Assert.IsType<MessageContent>(Create(PostOf("", attachments: cards)).Content);

        Assert.EndsWith("卡片 20", content.Text);
        Assert.DoesNotContain("卡片 21", content.Text);
    }

    // 沒有文字也沒有檔名，閱讀畫面顯示預覽那一行就好
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Content_NothingToShow_IsNull(bool hasFiles)
    {
        var item = Create(PostOf("  ", hasFiles: hasFiles, attachments: [new PostAttachment("只有替代文字", "", "", [])]));

        Assert.Null(item.Content);
    }

    /// <summary>「可安裝插件」小視窗的範例要和真的通知一樣。</summary>
    [Fact]
    public void PreviewSamples_LookLikeRealNotifications()
    {
        static (string, string) Line(string sender, MessageCategory category, string message) =>
            PreviewSamples.LineOf(NotificationFactory.Create(PostOf(message), Room with { DisplayName = "產品討論" }, category, sender, Link, isCatchUp: false));

        Assert.Equal(
            [
                Line("王小明", MessageCategory.Direct, "測試環境好了，可以看了"),
                Line("陳小華", MessageCategory.Mention, "@carol 下午三點開會"),
                Line("李大同", MessageCategory.ThreadReply, "改好了"),
            ],
            PreviewSamples.Of("Mattermost"));
    }
}
