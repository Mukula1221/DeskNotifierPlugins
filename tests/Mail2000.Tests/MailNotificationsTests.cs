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

        var item = MailNotifications.Create("id-1", mail, null, Open);

        Assert.Equal("id-1", item.Id);
        Assert.Equal("王小明", item.Title);
        Assert.Equal("測試環境好了", item.Body);
        Assert.Equal(sent, item.Time);
        Assert.Equal(Open, item.OpenUri);
        Assert.Equal(new NotificationKind("封", "新信"), item.Kind);
        Assert.Equal(MailNotifications.Kind, item.Kind);
        Assert.False(item.IsCatchUp);
        Assert.Equal(TimeSpan.Zero, item.HoldFor);
    }

    [Fact] public void FolderMail_HasThePathInFront()
    {
        var mail = new MailSummary(5, null, "王小明", "wang@example.com", "測試環境好了", null, Received, false, false);
        Assert.Equal("[專案/客戶A] 測試環境好了", MailNotifications.Create("i", mail, "專案/客戶A", Open).Body);
    }

    [Fact] public void MissingNameSubjectAndDate_StillMakeANotification()
    {
        var mail = new MailSummary(5, null, "  ", "wang@example.com", "   ", null, Received, false, false);
        var item = MailNotifications.Create("i", mail, null, Open);
        Assert.Equal("wang@example.com", item.Title);
        Assert.Equal("（沒有主旨）", item.Body);
        Assert.Equal(Received, item.Time);
    }

    [Fact] public void MissingNameAndAddress_GivesEmptyTitle()
    {
        var mail = new MailSummary(5, null, null, null, null, null, Received, false, false);
        var item = MailNotifications.Create("i", mail, "專案", Open);
        Assert.Equal("", item.Title);
        Assert.Equal("[專案] （沒有主旨）", item.Body);
    }

    [Fact] public void TrackedMailId_IsStable_AndUnambiguousWhenFolderHasSeparator()
    {
        var a = new TrackedMail("INBOX.a:1:2", 3, 4);
        Assert.Equal(a.Id, new TrackedMail("INBOX.a:1:2", 3, 4).Id);
        Assert.NotEqual(a.Id, new TrackedMail("INBOX.a", 1, 2).Id);
        Assert.NotEqual(new TrackedMail("x", 1, 12).Id, new TrackedMail("x", 11, 2).Id);
    }
}
