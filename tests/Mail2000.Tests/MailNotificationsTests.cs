using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class MailNotificationsTests
{
    private static readonly Uri Open = new("https://mail.example.com/");
    private static readonly DateTimeOffset Received = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact] public void InboxMail_HasSenderTitleAndSubjectBody()
    {
        var sent = Received.AddMinutes(-3);
        var mail = new MailSummary(5, "m@example.com", "王小明", "wang@example.com", "測試環境好了", sent, Received, false, false);

        var item = MailNotifications.Create("id-1", mail, Open);

        Assert.Equal("id-1", item.Id);
        Assert.Equal("王小明 <wang@example.com>", item.Title);
        Assert.Equal("測試環境好了", item.Body);
        Assert.Equal(sent, item.Time);
        Assert.Equal(Open, item.OpenUri);
        Assert.Equal(new NotificationKind("封", "新信"), item.Kind);
        Assert.Equal(MailNotifications.Kind, item.Kind);
        Assert.False(item.IsCatchUp);
        Assert.Equal(TimeSpan.Zero, item.HoldFor);
    }

    [Fact] public void MissingNameSubjectAndDate_StillMakeANotification()
    {
        var mail = new MailSummary(5, null, "  ", "wang@example.com", "   ", null, Received, false, false);
        var item = MailNotifications.Create("i", mail, Open);
        Assert.Equal("wang@example.com", item.Title);
        Assert.Equal("（沒有主旨）", item.Body);
        Assert.Equal(Received, item.Time);
    }

    [Fact] public void MissingNameAndAddress_GivesEmptyTitle()
    {
        var mail = new MailSummary(5, null, null, null, null, null, Received, false, false);
        var item = MailNotifications.Create("i", mail, Open);
        Assert.Equal("", item.Title);
        Assert.Equal("（沒有主旨）", item.Body);
    }

    private static NotificationItem Subject(string subject) =>
        MailNotifications.Create("i", new MailSummary(5, null, "王小明", "wang@example.com", subject, null, Received, false, false), Open);

    private static MessageContent Content(string text, params string[] attachments) =>
        new(text, ContentFormat.PlainText) { Attachments = [.. attachments.Select(a => new ContentAttachment(a, 10))] };

    // 純文字的信，預覽和內文是同一份
    private static NotificationItem WithContent(MessageContent content) => MailNotifications.WithContent(Subject("主旨"), content, content.Text);

    [Fact] public void WithContent_PreviewComesFromThePlainText_NotTheMarkdown()
    {
        var content = new MessageContent("**停機**通知，請看[公告](https://a.example/)", ContentFormat.Markdown);

        var item = MailNotifications.WithContent(Subject("主旨"), content, "停機通知，請看公告");

        Assert.Equal("主旨\n停機通知，請看公告", item.Body);
        Assert.Same(content, item.Content);
    }

    [Fact] public void WithContent_AddsTheStartOfTheTextOnTheSecondLine()
    {
        var content = Content("各位同仁好：\r\n\r\n  Vitals ESP 將於 12/10 停機維護。\n謝謝", "附件.pdf");

        var item = MailNotifications.WithContent(Subject("【MIS公告】停機通知"), content, content.Text);

        Assert.Equal("【MIS公告】停機通知\n各位同仁好： Vitals ESP 將於 12/10 停機維護。 謝謝", item.Body);
        Assert.Same(content, item.Content);
    }

    [Fact] public void WithContent_CutsLongTextAt100Characters()
    {
        var item = WithContent(Content(new string('字', 99) + "😀尾巴"));

        Assert.Equal("主旨\n" + new string('字', 99) + "😀…", item.Body);
    }

    [Fact] public void WithContent_NoText_ShowsTheFirstAttachmentAndHowManyMore()
    {
        Assert.Equal("主旨\n報價單.pdf", WithContent(Content("  \r\n ", "報價單.pdf")).Body);
        Assert.Equal("主旨\n報價單.pdf +2", WithContent(Content("", "報價單.pdf", "a.png", "b.png")).Body);
    }

    [Fact] public void WithContent_NoTextNoAttachments_KeepsOnlyTheSubject()
    {
        Assert.Equal("主旨", WithContent(Content(" ")).Body);
    }

    [Fact] public void TrackedMailId_IsStable_AndUnambiguousWhenFolderHasSeparator()
    {
        var a = new TrackedMail("INBOX.a:1:2", 3, 4);
        Assert.Equal(a.Id, new TrackedMail("INBOX.a:1:2", 3, 4).Id);
        Assert.NotEqual(a.Id, new TrackedMail("INBOX.a", 1, 2).Id);
        Assert.NotEqual(new TrackedMail("x", 1, 12).Id, new TrackedMail("x", 11, 2).Id);
    }

    /// <summary>「可安裝插件」小視窗的範例要和真的通知一樣。</summary>
    [Fact]
    public void PreviewSamples_LookLikeRealNotifications()
    {
        static NotificationItem Mail(string name, string address, string subject) =>
            MailNotifications.Create("i", new MailSummary(5, null, name, address, subject, null, Received, false, false), Open);
        var (meeting, quote) = (Content("會議室也換到五樓"), Content("", "報價單.pdf", "規格.pdf", "合約.pdf"));

        Assert.Equal(
            [
                PreviewSamples.LineOf(MailNotifications.WithContent(Mail("王小明", "wang@example.com", "週五會議改到下午三點"), meeting, meeting.Text)),
                PreviewSamples.LineOf(MailNotifications.WithContent(Mail("陳小華", "chen@example.com", "報價單"), quote, quote.Text)),
            ],
            PreviewSamples.Of("Mail2000"));
    }
}
