using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Tests.Rules;

public class NotificationFactoryTests
{
    private static readonly Channel Room = new("c1", "t1", "O", "test-env", "測試環境", 0);
    private static readonly Uri Link = new("https://chat.example.com/team-a/pl/p1");

    private static Post PostOf(string message = "你好", bool hasFiles = false, string type = "", IReadOnlyList<PostAttachment>? attachments = null) =>
        new("p1", "c1", "", "u2", message, type, 1_765_100_000_000, hasFiles, false, false, "", attachments ?? []);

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
        Assert.Equal("  開會了\n請看  ", item.Body);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_765_100_000_000), item.Time);
        Assert.Equal(Link, item.OpenUri);
    }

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

    [Fact] public void AttachmentOnly_UsesFirstAttachmentThatHasText()
    {
        var empty = new PostAttachment("", "", "", ["欄位值"]);
        var second = new PostAttachment("第二張", "", "", []);

        Assert.Equal("第二張", Create(PostOf("", attachments: [empty, second])).Body);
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
}
