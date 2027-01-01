using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk.Testing;
using MailKit.Net.Imap;

namespace DeskNotifier.Plugins.Email.Tests;

public class GmailTabsTests
{
    private const string Label = "A 標籤";

    private readonly Bench _bench = new Bench().Set("skipTabs", """["promotions","social"]""");

    private FakeMailbox Mailbox => _bench.Mailbox;

    private string? _checkpoint;

    private async Task<List<string>> PollAsync()
    {
        var context = await _bench.RunAsync(checkpoint: _checkpoint);
        _checkpoint = context.Checkpoint;
        _log = [.. context.Calls.Where(c => c.StartsWith("Log ", StringComparison.Ordinal))];
        _bench.Time.Advance(TimeSpan.FromMinutes(1));
        return [.. context.Items.Select(i => i.Body.Split('\n')[0])];
    }

    private List<string> _log = [];

    private uint Deliver(string subject, params string[] tabs)
    {
        var uid = Mailbox.Deliver("INBOX", _bench.Now, subject, messageId: $"{subject}@example.com");
        Mailbox.SetTabs("INBOX", uid, tabs);
        return uid;
    }

    private int Questions => Mailbox.Calls.Count(c => c.Contains(" FindInTabs ", StringComparison.Ordinal));

    [Fact]
    public async Task ChosenTabs_AreSkipped_OthersAreNotified()
    {
        await PollAsync();
        Deliver("折扣", "promotions");
        Deliver("交友邀請", "social");
        Deliver("對帳單", "updates");
        Deliver("同事的信");
        Deliver("兩邊都有", "updates", "promotions");

        Assert.Equal(["對帳單", "同事的信"], await PollAsync());
        Assert.Contains("Log 收件夾：跳過 3 封不用跳通知的分頁", _log);

        // 沒有新信就不用問
        Assert.Equal(1, Questions);
        Assert.Empty(await PollAsync());
        Assert.Equal(1, Questions);
    }

    // 同一封信在標籤裡也看得到。標籤排在收件匣前面也一樣
    [Theory, InlineData(true), InlineData(false)]
    public async Task SkippedMail_IsNotNotifiedFromALabelEither(bool inTheSamePoll)
    {
        var bench = new Bench(labelFirst: Label).Set("skipTabs", """["promotions"]""");
        var checkpoint = (await bench.RunAsync()).Checkpoint;
        bench.Time.Advance(TimeSpan.FromMinutes(1));
        bench.Mailbox.SetTabs("INBOX", bench.Mailbox.Deliver("INBOX", bench.Now, "折扣", messageId: "a@example.com"), ["promotions"]);
        if (inTheSamePoll) bench.Mailbox.Deliver(Label, bench.Now, "折扣", messageId: "a@example.com");

        var first = await bench.RunAsync(checkpoint: checkpoint);
        Assert.Empty(first.Items);

        bench.Time.Advance(TimeSpan.FromMinutes(1));
        if (!inTheSamePoll) bench.Mailbox.Deliver(Label, bench.Now, "折扣", messageId: "a@example.com");
        Assert.Empty((await bench.RunAsync(checkpoint: first.Checkpoint)).Items);
    }

    // 過濾器「略過收件匣」又貼標籤的信，是使用者自己分好的
    [Fact]
    public async Task MailOnlyInALabel_IsNotified_WhateverItsTab()
    {
        Mailbox.AddFolder(Label);
        await PollAsync();
        Mailbox.SetTabs(Label, Mailbox.Deliver(Label, _bench.Now, "折扣"), ["promotions"]);

        Assert.Equal(["折扣"], await PollAsync());
        Assert.Equal(0, Questions);
    }

    [Theory, InlineData("gmail", "[]"), InlineData("yahoo", """["promotions"]""")]
    public async Task NothingChosen_OrNotGmail_DoesNotAsk(string service, string tabs)
    {
        _bench.Set("service", service).Set("skipTabs", tabs);
        await PollAsync();
        Deliver("折扣", "promotions");

        Assert.Equal(["折扣"], await PollAsync());
        Assert.Equal(0, Questions);
    }

    [Fact]
    public async Task HostRefusesToSay_NotifiesEverything()
    {
        await PollAsync();
        Mailbox.RefusesTabs = true;
        Deliver("折扣", "promotions");
        Deliver("同事的信");

        Assert.Equal(["折扣", "同事的信"], await PollAsync());
        Assert.Contains("Log 收件夾：問不到信在哪個分頁，全部照跳", _log);
    }

    // 從舊的設定檔匯入時，可能有不認得的名稱。不能原樣放進搜尋
    [Fact]
    public async Task UnknownTab_IsIgnored()
    {
        _bench.Set("skipTabs", """["promotions OR in:anywhere"]""");
        await PollAsync();
        Deliver("折扣", "promotions");

        Assert.Equal(["折扣"], await PollAsync());
        Assert.Equal(0, Questions);
    }

    // 真的協定：一個分頁問一次，只問這幾封
    [Fact]
    public async Task Imap_AsksGmailInItsOwnSearchLanguage()
    {
        using var server = new FakeImapServer { IsGmail = true };
        server.AddFolder("INBOX").Add(new FakeMail(1, Categories: ["promotions"]), new FakeMail(2, Categories: ["promotions"]), new FakeMail(3, Categories: ["social"]), new FakeMail(4, Categories: ["updates"]), new FakeMail(5));
        using var imap = new ImapMailServer(server.Port, (_, _, _, _) => true);
        await imap.SignInAsync("127.0.0.1", "ming", "right", CancellationToken.None);

        Assert.Equal([2u, 3u], (await imap.FindInTabsAsync("INBOX", [2, 3, 4, 5], ["promotions", "social"], CancellationToken.None))!.Order());

        var searches = server.Commands.Where(c => c.Contains("X-GM-RAW", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, searches.Count);
        Assert.All(searches, c => Assert.Contains("2:5", c));
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("SELECT", StringComparison.Ordinal));

        server.GmailSearchRefused = true;
        Assert.Null(await imap.FindInTabsAsync("INBOX", [2], ["promotions"], CancellationToken.None));
    }

    [Fact]
    public async Task Imap_KnowsTheMailNumber_OnlyOnGmail()
    {
        foreach (var isGmail in new[] { true, false })
        {
            using var server = new FakeImapServer { IsGmail = isGmail };
            server.AddFolder("INBOX").Add(new FakeMail(1, GmailId: 0x18f0abcdef123456));
            using var imap = new ImapMailServer(server.Port, (_, _, _, _) => true);
            await imap.SignInAsync("127.0.0.1", "ming", "right", CancellationToken.None);

            Assert.Equal(isGmail ? 0x18f0abcdef123456ul : null, Assert.Single(await imap.FetchNewAsync("INBOX", 1, 10, CancellationToken.None)).GmailId);
        }
    }
}
