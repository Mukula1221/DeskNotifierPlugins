using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.Email.Tests;

public class JunkMailTests
{
    private const string Junk = "[Gmail]/垃圾郵件";

    private readonly Bench _bench = new Bench().Gmail().Set("junk", "true");

    private FakeMailbox Mailbox => _bench.Mailbox;

    private string? _checkpoint;

    private async Task<RecordingContext> PollAsync()
    {
        var context = await _bench.RunAsync(checkpoint: _checkpoint);
        _checkpoint = context.Checkpoint;
        _bench.Time.Advance(TimeSpan.FromMinutes(1));
        return context;
    }

    private async Task<NotificationItem> ReceiveAsync(string? text, bool isHtml = false, params MailAttachment[] attachments)
    {
        await PollAsync();
        var uid = Mailbox.Deliver(Junk, _bench.Now, "您的包裹無法投遞", "Amy", "amy@example.com", gmailId: 0x18f0abcdef123456);
        Mailbox.SetBody(Junk, uid, text, isHtml, attachments);
        return Assert.Single((await PollAsync()).Items);
    }

    [Fact]
    public async Task IsNotified_AndSaysItIsJunk()
    {
        var item = await ReceiveAsync("請在 24 小時內確認地址");

        Assert.Equal("Amy <amy@example.com>", item.Title);
        Assert.Equal("[垃圾郵件] 您的包裹無法投遞\n請在 24 小時內確認地址", item.Body);
        Assert.Equal(new NotificationKind("封", "垃圾郵件"), item.Kind);

        // 直接打開那一封的網址，真的 Gmail 打不開
        Assert.Equal("https://mail.google.com/mail/?authuser=ming%40example.com#spam", item.OpenUri.AbsoluteUri);
    }

    [Fact]
    public async Task Off_DoesNotLookAtTheFolder()
    {
        _bench.Set("junk", "");
        await PollAsync();
        Mailbox.Deliver(Junk, _bench.Now);

        Assert.Empty((await PollAsync()).Items);
        Assert.DoesNotContain(Mailbox.Calls, c => c.Contains(Junk, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TurningItOn_DoesNotNotifyTheOldOnes()
    {
        _bench.Set("junk", "");
        await PollAsync();
        for (var i = 0; i < 30; i++) Mailbox.Deliver(Junk, _bench.Now.AddHours(-2 - i));

        _bench.Set("junk", "true");

        Assert.Empty((await PollAsync()).Items);
        Mailbox.Deliver(Junk, _bench.Now);
        Assert.Single((await PollAsync()).Items);
    }

    // 正在通知的那幾則不再追蹤，和勾選「不用跳通知的資料夾」一樣
    [Fact]
    public async Task TurningItOff_MarksTheNotificationsRead()
    {
        var item = await ReceiveAsync("內文");
        _bench.Set("junk", "");

        Assert.Contains($"MarkRead {item.Id}", (await PollAsync()).Calls);
    }

    // 垃圾郵件常假冒成你自己寄的，寄出時間也亂寫
    [Fact]
    public async Task ForgedSenderAndDate_AreStillNotified()
    {
        await PollAsync();
        Mailbox.Deliver(Junk, _bench.Now, "你的帳號被盜了", "Ming", Bench.Account, sent: _bench.Now.AddYears(-1));
        Mailbox.Deliver("INBOX", _bench.Now, "自己寄的", "Ming", Bench.Account);

        Assert.Equal("[垃圾郵件] 你的帳號被盜了\n內文", Assert.Single((await PollAsync()).Items).Body);
    }

    // 不能點「按這裡」就跑到看不見的網址
    [Fact]
    public async Task Html_BecomesPlainText_WithTheRealAddress()
    {
        var item = await ReceiveAsync("""<h1>包裹</h1><p>請<a href="https://evil.example/x">按這裡</a>確認</p><img src="https://evil.example/pixel.png">""", isHtml: true);

        Assert.Equal(ContentFormat.PlainText, item.Content!.Format);
        Assert.Contains("按這裡", item.Content.Text);
        Assert.Contains("https://evil.example/x", item.Content.Text);
        Assert.DoesNotContain("pixel.png", item.Content.Text);
        Assert.Empty(item.Content.Media);

        // 通知那一行不放網址
        Assert.DoesNotContain("evil.example", item.Body);
    }

    [Fact]
    public async Task Attachments_AreListed_ButCannotBeDownloaded()
    {
        var item = await ReceiveAsync("內文", attachments: new MailAttachment("發票.zip", 1234) { Section = "2", Md5 = "0123456789abcdef0123456789abcdef" });

        var a = Assert.Single(item.Content!.Attachments);
        Assert.Equal(("發票.zip", 1234L), (a.Name, a.Size));
        Assert.Null(a.Reference);
        Assert.Null(a.Checksum);
    }

    [Fact]
    public async Task OtherHosts_FindTheFolderByName()
    {
        var bench = new Bench().Set("service", "yahoo").Set("junk", "true").AddFolders(("Bulk", FolderRole.Normal, true));
        var checkpoint = (await bench.RunAsync()).Checkpoint;
        bench.Time.Advance(TimeSpan.FromMinutes(1));
        bench.Mailbox.Deliver("Bulk", bench.Now, "中獎通知");

        var item = Assert.Single((await bench.RunAsync(checkpoint: checkpoint)).Items);
        Assert.StartsWith("[垃圾郵件] 中獎通知", item.Body);
        Assert.Equal("https://mail.yahoo.com/", item.OpenUri.AbsoluteUri);
    }

    // 在網頁按「這不是垃圾郵件」：通知拿掉，信在收件匣不會再跳一次
    [Fact]
    public async Task NotJunkAfterAll_RemovesTheNotification()
    {
        await PollAsync();
        var uid = Mailbox.Deliver(Junk, _bench.Now, messageId: "a@example.com");
        var item = Assert.Single((await PollAsync()).Items);

        Mailbox.RemoveMail(Junk, uid);
        Mailbox.Deliver("INBOX", _bench.Now, messageId: "a@example.com");
        var next = await PollAsync();

        Assert.Contains($"MarkDeleted {item.Id}", next.Calls);
        Assert.Empty(next.Items);
    }
}
