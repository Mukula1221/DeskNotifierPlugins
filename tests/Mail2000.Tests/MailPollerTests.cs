using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class MailPollerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
    private static readonly Uri Open = new("https://mail.example.com/webmail");
    private const string Account = "ming@example.com";

    private readonly FakeMailbox _mailbox = new FakeMailbox().AddFolder("INBOX", FolderRole.Inbox);
    private readonly FakeTimeProvider _time = new(Start);
    private readonly List<string> _log = [];

    private DateTimeOffset Now => _time.GetUtcNow();

    // 每一輪都用新的連線，順便確認 MailPoller 不靠連線記東西
    private Task<PollResult> PollAsync(string? checkpoint, params string[] skipped) =>
        new MailPoller(_mailbox.Connect(), new MailSettings(Account, skipped, Open), _time, _log.Add).PollAsync(checkpoint, CancellationToken.None);

    // 下一輪是一分鐘之後
    private async Task<string> PollAndWaitAsync(string? checkpoint, params string[] skipped)
    {
        var result = await PollAsync(checkpoint, skipped);
        _time.Advance(TimeSpan.FromMinutes(1));
        return result.Checkpoint;
    }

    private static Checkpoint Parsed(PollResult result) => Checkpoint.Parse(result.Checkpoint)!;

    [Fact]
    public async Task FirstPoll_OnlyRemembersPositions()
    {
        _mailbox.AddFolder("專案");
        _mailbox.Deliver("INBOX", Now.AddMinutes(-1));
        _mailbox.Deliver("INBOX", Now.AddMinutes(-1));
        _mailbox.Deliver("專案", Now.AddMinutes(-1));

        var result = await PollAsync(null);

        Assert.Empty(result.Items);
        Assert.Empty(result.ReadElsewhere);
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("FetchNew") || c.Contains("GetStates"));
        var checkpoint = Parsed(result);
        Assert.Equal(new FolderPosition(1, 3), checkpoint.Folders["INBOX"]);
        Assert.Equal(new FolderPosition(1, 2), checkpoint.Folders["專案"]);
        Assert.Equal(Start, checkpoint.LastPollAt);
        Assert.Empty(checkpoint.Unread);
        Assert.Empty(checkpoint.RecentMessageIdHashes);
    }

    [Fact]
    public async Task NewInboxMail_IsNotified()
    {
        _mailbox.Deliver("INBOX", Now.AddDays(-2));
        var checkpoint = await PollAndWaitAsync(null);
        var sent = Now.AddMinutes(-2);
        var uid = _mailbox.Deliver("INBOX", Now, subject: "測試環境好了", fromName: "王小明", messageId: "abc@example.com", sent: sent);

        var result = await PollAsync(checkpoint);

        var item = Assert.Single(result.Items);
        Assert.Equal($"1:{uid}:INBOX", item.Id);
        Assert.Equal("王小明 <wang@example.com>", item.Title);
        Assert.Equal("測試環境好了\n內文", item.Body);
        Assert.Equal(sent, item.Time);
        Assert.Equal(Open, item.OpenUri);
        Assert.Equal(MailNotifications.Kind, item.Kind);
        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == "FetchNew INBOX 2 200");
        var next = Parsed(result);
        Assert.Equal([new TrackedMail("INBOX", 1, uid)], next.Unread);
        Assert.Equal([MailRules.HashMessageId("abc@example.com")!], next.RecentMessageIdHashes);
        Assert.Equal(new FolderPosition(1, 3), next.Folders["INBOX"]);
        Assert.Equal(Start.AddMinutes(1), next.LastPollAt);
    }

    [Fact]
    public async Task MailFiledIntoAUserFolder_IsNotified_WithThePath()
    {
        _mailbox.AddFolder("專案").AddFolder("專案/客戶A");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("INBOX", Now, subject: "午餐");
        _mailbox.Deliver("專案/客戶A", Now.AddSeconds(-30), subject: "報價");

        var result = await PollAsync(checkpoint);

        // 照收到的時間由舊到新排，不是照資料夾的順序
        Assert.Equal(["報價\n內文", "午餐\n內文"], result.Items.Select(i => i.Body));
        Assert.Equal("1:1:專案/客戶A", result.Items[0].Id);
    }

    [Fact]
    public async Task MailFiledIntoTrash_IsNotNotified()
    {
        _mailbox.AddFolder("Deleted", FolderRole.Trash).AddFolder("資源回收筒").AddFolder("垃圾郵件").AddFolder("資源回收筒/舊的");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("Deleted", Now);
        _mailbox.Deliver("資源回收筒", Now);
        _mailbox.Deliver("垃圾郵件", Now);
        _mailbox.Deliver("資源回收筒/舊的", Now);

        var result = await PollAsync(checkpoint);

        Assert.Empty(result.Items);
        Assert.All(_mailbox.Calls, c => Assert.DoesNotContain("回收筒", c));
        Assert.All(_mailbox.Calls, c => Assert.DoesNotContain("Deleted", c));
        Assert.All(_mailbox.Calls, c => Assert.DoesNotContain("垃圾郵件", c));
    }

    [Fact]
    public async Task SkippedFolderAndItsSubfolders_AreNotPolled()
    {
        _mailbox.AddFolder("電子報").AddFolder("電子報/廠商A").AddFolder("專案");
        var checkpoint = await PollAndWaitAsync(null, "電子報");
        // 勾了之後才新建的子資料夾也不看
        _mailbox.AddFolder("電子報/廠商B");
        _mailbox.Deliver("電子報", Now);
        _mailbox.Deliver("電子報/廠商A", Now);
        _mailbox.Deliver("電子報/廠商B", Now);
        _mailbox.Deliver("專案", Now, subject: "要看的");

        var result = await PollAsync(checkpoint, "電子報");

        Assert.Equal(["要看的\n內文"], result.Items.Select(i => i.Body));
        Assert.All(_mailbox.Calls, c => Assert.DoesNotContain("電子報", c));
        Assert.Equivalent(new[] { "INBOX", "專案" }, Parsed(result).Folders.Keys.ToArray());
    }

    [Fact]
    public async Task NewFolder_NotifiesNewMail_ButNotOldMailInside()
    {
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.AddFolder("報價單");
        _mailbox.Deliver("報價單", Now.AddDays(-7), subject: "上週的");
        var fresh = _mailbox.Deliver("報價單", Now, subject: "剛到的");

        var result = await PollAsync(checkpoint);

        var item = Assert.Single(result.Items);
        Assert.Equal($"1:{fresh}:報價單", item.Id);
        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == "FetchNew 報價單 1 200");
        Assert.Contains("報價單：跳過 1 封搬來的舊信", _log);
        Assert.Equal(new FolderPosition(1, 3), Parsed(result).Folders["報價單"]);
    }

    [Fact]
    public async Task ChangedUidValidity_IsTreatedAsANewFolder()
    {
        _mailbox.AddFolder("專案", validity: 7);
        _mailbox.Deliver("專案", Now.AddDays(-3), subject: "舊的");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.SetValidity("專案", 8);
        var fresh = _mailbox.Deliver("專案", Now, subject: "新的");

        var result = await PollAsync(checkpoint);

        // 從 UID 1 開始讀，舊信被「搬來的舊信」擋掉，沒有整個資料夾跳出來
        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == "FetchNew 專案 1 200");
        var item = Assert.Single(result.Items);
        Assert.Equal($"8:{fresh}:專案", item.Id);
        Assert.Single(_log, l => l.Contains("專案") && l.Contains("重建"));
        Assert.Equal(new FolderPosition(8, 3), Parsed(result).Folders["專案"]);
    }

    [Fact]
    public async Task MailMovedAfterBeingNotified_IsDeletedAndNotNotifiedAgain()
    {
        _mailbox.AddFolder("專案");
        var checkpoint = await PollAndWaitAsync(null);
        var received = Now;
        var uid = _mailbox.Deliver("INBOX", received, messageId: "moved@example.com");
        var second = await PollAsync(checkpoint);
        Assert.Single(second.Items);
        _time.Advance(TimeSpan.FromMinutes(1));

        // 使用者在網頁把信拖到「專案」：收件夾裡沒了，專案裡多一封同樣 Message-ID、收到時間不變的信
        _mailbox.RemoveMail("INBOX", uid);
        _mailbox.Deliver("專案", received, messageId: "moved@example.com");
        var third = await PollAsync(second.Checkpoint);

        Assert.Empty(third.Items);
        Assert.Equal([$"1:{uid}:INBOX"], third.DeletedElsewhere);
        Assert.Empty(third.ReadElsewhere);
        Assert.Empty(Parsed(third).Unread);
        Assert.Contains("專案：跳過 1 封搬來的舊信", _log);
    }

    [Fact]
    public async Task SameMailInTwoFolders_IsNotifiedOnce()
    {
        _mailbox.AddFolder("專案");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("INBOX", Now, messageId: "same@example.com");
        _mailbox.Deliver("專案", Now, messageId: "same@example.com");

        var result = await PollAsync(checkpoint);

        Assert.Equal(["1:1:INBOX"], result.Items.Select(i => i.Id));
        var next = Parsed(result);
        Assert.Single(next.Unread);
        Assert.Single(next.RecentMessageIdHashes);
    }

    [Fact]
    public async Task ReadOnesAreRead_DeletedOrGoneOnesAreDeleted()
    {
        _mailbox.AddFolder("改名前").AddFolder("壞掉").AddFolder("重建");
        var checkpoint = await PollAndWaitAsync(null);
        var seen = _mailbox.Deliver("INBOX", Now);
        var deleted = _mailbox.Deliver("INBOX", Now);
        var gone = _mailbox.Deliver("INBOX", Now);
        var stillUnread = _mailbox.Deliver("INBOX", Now);
        _mailbox.Deliver("改名前", Now);
        _mailbox.Deliver("壞掉", Now);
        _mailbox.Deliver("重建", Now);
        var second = await PollAsync(checkpoint);
        Assert.Equal(7, second.Items.Count);
        _time.Advance(TimeSpan.FromMinutes(1));

        _mailbox.SetFlags("INBOX", seen, isSeen: true);
        _mailbox.SetFlags("INBOX", deleted, isDeleted: true);
        _mailbox.RemoveMail("INBOX", gone);
        _mailbox.RemoveFolder("改名前");
        _mailbox.Break("壞掉");
        _mailbox.SetValidity("重建", 2);
        var third = await PollAsync(second.Checkpoint);

        // 「壞掉」還在清單上，只是這一輪打不開，裡面的通知要留著
        Assert.Equivalent(
            new[] { $"1:{seen}:INBOX", "1:1:改名前" },
            third.ReadElsewhere);
        Assert.Equivalent(
            new[] { $"1:{deleted}:INBOX", $"1:{gone}:INBOX", "1:1:重建" },
            third.DeletedElsewhere);
        Assert.Equal([new TrackedMail("INBOX", 1, stillUnread), new TrackedMail("壞掉", 1, 1)], Parsed(third).Unread);
        Assert.Empty(third.Items);
    }

    [Fact]
    public async Task SeenAndDeleted_IsDeleted()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        var second = await PollAsync(checkpoint);
        Assert.Single(second.Items);
        _time.Advance(TimeSpan.FromMinutes(1));

        _mailbox.SetFlags("INBOX", uid, isSeen: true, isDeleted: true);
        var third = await PollAsync(second.Checkpoint);

        Assert.Equal([$"1:{uid}:INBOX"], third.DeletedElsewhere);
        Assert.Empty(third.ReadElsewhere);
        Assert.Empty(Parsed(third).Unread);
    }

    [Fact]
    public async Task TrackedMailInABrokenFolder_IsKept_UntilTheFolderOpensAgain()
    {
        _mailbox.AddFolder("專案");
        var checkpoint = await PollAndWaitAsync(null);
        var read = _mailbox.Deliver("專案", Now);
        var unread = _mailbox.Deliver("專案", Now);
        var second = await PollAsync(checkpoint);
        Assert.Equal(2, second.Items.Count);
        _time.Advance(TimeSpan.FromMinutes(1));

        // 打不開的這一輪使用者在網頁讀了一封，下一輪打得開才收掉那一封
        _mailbox.Break("專案");
        _mailbox.SetFlags("專案", read, isSeen: true);
        var third = await PollAsync(second.Checkpoint);
        Assert.Empty(third.ReadElsewhere);
        Assert.Equal([new TrackedMail("專案", 1, read), new TrackedMail("專案", 1, unread)], Parsed(third).Unread);
        _time.Advance(TimeSpan.FromMinutes(1));

        // 問位置成功，問狀態時才打不開，一樣留著
        _mailbox.Break("專案", false);
        _mailbox.HideStates("專案");
        var fourth = await PollAsync(third.Checkpoint);
        Assert.Empty(fourth.ReadElsewhere);
        Assert.Equal(2, Parsed(fourth).Unread.Count);
        _time.Advance(TimeSpan.FromMinutes(1));

        _mailbox.HideStates("專案", false);
        var fifth = await PollAsync(fourth.Checkpoint);

        Assert.Equal([$"1:{read}:專案"], fifth.ReadElsewhere);
        Assert.Empty(fifth.DeletedElsewhere);
        Assert.Equal([new TrackedMail("專案", 1, unread)], Parsed(fifth).Unread);
        Assert.Empty(fifth.Items);
    }

    [Fact]
    public async Task TrackedMailInANowSkippedFolder_IsReadElsewhere()
    {
        _mailbox.AddFolder("電子報");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("電子報", Now);
        var second = await PollAsync(checkpoint);
        Assert.Single(second.Items);
        _time.Advance(TimeSpan.FromMinutes(1));

        var third = await PollAsync(second.Checkpoint, "電子報");

        Assert.Equal(["1:1:電子報"], third.ReadElsewhere);
        Assert.Empty(third.DeletedElsewhere);
        var next = Parsed(third);
        Assert.Empty(next.Unread);
        Assert.DoesNotContain("電子報", next.Folders.Keys);
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("GetStates 電子報"));
    }

    [Fact]
    public async Task BrokenUserFolder_IsSkipped_OthersStillWork()
    {
        _mailbox.AddFolder("專案").AddFolder("報價單");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("專案", Now, subject: "晚點才看得到");
        _mailbox.Deliver("報價單", Now, subject: "照常");
        _mailbox.Break("專案");

        var second = await PollAsync(checkpoint);

        Assert.Equal(["照常\n內文"], second.Items.Select(i => i.Body));
        Assert.Single(_log, l => l.StartsWith("專案：") && l.Contains("打不開"));
        Assert.Equal(new FolderPosition(1, 1), Parsed(second).Folders["專案"]);

        // 修好之後從上次記的位置接著讀，中間到的信不會漏
        _time.Advance(TimeSpan.FromMinutes(1));
        _mailbox.Break("專案", false);
        var third = await PollAsync(second.Checkpoint);
        Assert.Equal(["晚點才看得到\n內文"], third.Items.Select(i => i.Body));
    }

    [Fact]
    public async Task BrokenInbox_IsUnreachable()
    {
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Break("INBOX");

        var first = await Assert.ThrowsAsync<PluginUnreachableException>(() => PollAsync(null));
        var later = await Assert.ThrowsAsync<PluginUnreachableException>(() => PollAsync(checkpoint));

        Assert.Equal("登入成功，但是收件夾打不開", first.Message);
        Assert.Equal("登入成功，但是收件夾打不開", later.Message);
        Assert.IsType<FolderUnavailableException>(later.InnerException);
    }

    [Fact]
    public async Task CatchUp_TakesAtMostTheNewest200PerFolder_AndSkipsMailOlderThan30Days()
    {
        var checkpoint = await PollAndWaitAsync(null);
        // 電腦關了 40 天：前 70 封是 39 天多以前收到的，後 190 封是 10 天前收到的
        var lastPoll = Now;
        for (var i = 0; i < 70; i++) _mailbox.Deliver("INBOX", lastPoll.AddHours(1));
        for (var i = 0; i < 190; i++) _mailbox.Deliver("INBOX", lastPoll.AddDays(30).AddMinutes(i));
        _time.Advance(TimeSpan.FromDays(40));

        var result = await PollAsync(checkpoint);

        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == "FetchNew INBOX 1 200");
        Assert.Equal(190, result.Items.Count);
        Assert.Equal("1:71:INBOX", result.Items[0].Id);
        Assert.Equal("1:260:INBOX", result.Items[^1].Id);
        Assert.Contains(_log, l => l.StartsWith("收件夾：") && l.Contains("200 封"));
        Assert.Contains("收件夾：跳過 10 封 30 天前的信", _log);
        Assert.Equal(new FolderPosition(1, 261), Parsed(result).Folders["INBOX"]);
    }

    [Fact]
    public async Task UnreadableCheckpoint_IsTreatedAsFirstPoll()
    {
        _mailbox.AddFolder("專案");
        _mailbox.Deliver("INBOX", Now);
        _mailbox.Deliver("專案", Now);
        var tracked = new Checkpoint(Start, new Dictionary<string, FolderPosition> { ["INBOX"] = new(1, 1) }, [], []).Serialize();

        foreach (var unreadable in new[] { "", "   ", "不是 JSON", """{"v":999}""", tracked.Replace("\"v\":1", "\"v\":0") })
        {
            var result = await PollAsync(unreadable);

            Assert.Empty(result.Items);
            Assert.Empty(result.ReadElsewhere);
            Assert.Equal(new FolderPosition(1, 2), Parsed(result).Folders["INBOX"]);
            Assert.Equal(new FolderPosition(1, 2), Parsed(result).Folders["專案"]);
        }

        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("FetchNew") || c.Contains("GetStates"));
    }

    [Fact]
    public async Task LogNeverContainsSubjectOrSender()
    {
        const string Subject = "機密主旨-不能出現-123";
        const string Name = "寄件人名稱-不能出現-456";
        const string Address = "sender-hidden-789@example.com";
        _mailbox.AddFolder("專案", validity: 3).AddFolder("壞掉");
        _mailbox.Deliver("專案", Now.AddDays(-3), Subject, Name, Address);
        var checkpoint = await PollAndWaitAsync(null);

        _mailbox.SetValidity("專案", 4);
        _mailbox.Break("壞掉");
        _mailbox.Deliver("INBOX", Now.AddDays(-5), Subject, Name, Address);
        _mailbox.Deliver("INBOX", Now, Subject, Name, Address, isSeen: true);
        _mailbox.Deliver("INBOX", Now, Subject, Name, Account);
        _mailbox.Deliver("INBOX", Now.AddDays(-40), Subject, Name, Address);
        var result = await PollAsync(checkpoint);

        Assert.Empty(result.Items);
        Assert.NotEmpty(_log);
        foreach (var secret in new[] { Subject, Name, Address, Account })
        {
            Assert.All(_log, line => Assert.DoesNotContain(secret, line));
            Assert.DoesNotContain(secret, result.Checkpoint);
        }
    }


    [Fact]
    public async Task NotifiedMail_CarriesItsText_AndAttachments()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, "測試環境好了\n請看 https://docs.example.com/guide", attachments: [new MailAttachment("報表.xlsx", 2048) { Section = "2", TransferEncoding = "base64", Md5 = "9e107d9d372bb6826bd81d3542a419d6" }]);

        var content = Assert.Single((await PollAsync(checkpoint)).Items).Content;

        Assert.NotNull(content);
        Assert.Equal("測試環境好了\n請看 https://docs.example.com/guide", content.Text);
        Assert.Equal(ContentFormat.PlainText, content.Format);
        var attachment = Assert.Single(content.Attachments);
        Assert.Equal(("報表.xlsx", 2048L, new ContentChecksum("MD5", "9e107d9d372bb6826bd81d3542a419d6")), (attachment.Name, attachment.Size, attachment.Checksum));
        var file = MailFile.Parse(attachment.Reference!)!;
        Assert.Equal(("INBOX", uid, "2", "base64", $"{uid}.INBOX@example.com"), (file.Mail.Folder, file.Mail.Uid, file.Section, file.Encoding, file.MessageId));
        Assert.False(content.IsTruncated);
        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == $"FetchText INBOX {uid} {MailContent.NormalBytes}");
    }

    // 系統通知和清單：第一行主旨，第二行內文的開頭
    [Fact]
    public async Task NotifiedMail_BodyIsTheSubjectThenTheStartOfTheText()
    {
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("INBOX", Now, subject: "測試環境好了");

        var item = Assert.Single((await PollAsync(checkpoint)).Items);

        Assert.Equal("測試環境好了\n內文", item.Body);
        Assert.Equal("內文", item.Content!.Text);
    }

    [Fact]
    public async Task HtmlMail_BecomesMarkdown_WithoutScriptsOrImages()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now, subject: "測試環境");
        _mailbox.SetBody("INBOX", uid, """
            <html><head><style>p { color: red }</style><script>alert('x')</script></head>
            <body><p>測試環境<b>好了</b></p><p><a href="https://docs.example.com/guide">說明</a></p>
            <img src="https://tracker.example/p.gif" alt="公司標誌"><div hidden>看不到</div></body></html>
            """, isHtml: true);

        var item = Assert.Single((await PollAsync(checkpoint)).Items);
        var text = item.Content!.Text;

        Assert.Equal(ContentFormat.Markdown, item.Content.Format);
        Assert.Contains("測試環境**好了**", text);
        Assert.Contains("[說明](https://docs.example.com/guide)", text);
        Assert.Contains("公司標誌", text);
        Assert.Equal("測試環境\n測試環境好了 說明 公司標誌", item.Body);
        Assert.DoesNotContain("tracker.example", text);
        Assert.DoesNotContain("alert", text);
        Assert.DoesNotContain("color", text);
        Assert.DoesNotContain("看不到", text);
    }

    [Fact]
    public async Task LongHtmlMail_IsTruncated_EvenWhenFetchedWhole()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, string.Concat(Enumerable.Range(0, 400).Select(i => $"<p><a href=\"https://t.example/{new string('x', 80)}/{i}\">第 {i} 段</a></p>")), isHtml: true);

        var content = Assert.Single((await PollAsync(checkpoint)).Items).Content!;

        Assert.Equal(ContentFormat.Markdown, content.Format);
        Assert.True(content.IsTruncated);
    }

    [Fact]
    public async Task HtmlTooDeepForMarkdown_FallsBackToPlainText()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, string.Concat(Enumerable.Repeat("<div>", 300)) + "<b>裡面</b>", isHtml: true);

        var content = Assert.Single((await PollAsync(checkpoint)).Items).Content!;

        Assert.Equal(ContentFormat.PlainText, content.Format);
        Assert.Equal("裡面", content.Text.Trim());
    }

    [Fact]
    public async Task HtmlThatCannotBeConverted_HasNoContent_AndTheLogSaysHowMany()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now, subject: "很深的信");
        _mailbox.SetBody("INBOX", uid, string.Concat(Enumerable.Repeat("<div>", 5000)) + "裡面", isHtml: true);
        _mailbox.Deliver("INBOX", Now);

        var items = (await PollAsync(checkpoint)).Items;

        Assert.Null(items[0].Content);
        Assert.NotNull(items[1].Content);
        Assert.Contains("1 封信的內文轉不出來", _log);
        Assert.All(_log, line => Assert.DoesNotContain("很深的信", line));
    }

    // 這封信讓整輪失敗的話，之後每一輪都碰到同一封，主程式試幾次就把插件停掉，從此收不到通知
    [Fact]
    public async Task HtmlWithALinkThatBreaksUri_IsStillNotified()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, "<p>您好</p><a href=\"//&#x202E;\">說明</a>", isHtml: true);

        var content = Assert.Single((await PollAsync(checkpoint)).Items).Content!;

        Assert.Equal("您好\n\n說明", content.Text);
    }

    [Fact]
    public async Task BodyThatFailsUnexpectedly_HasNoContent_OthersAreFine()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now, subject: "很怪的信");
        _mailbox.SetBody("INBOX", uid, "內文", attachments: [null!]);
        _mailbox.Deliver("INBOX", Now);

        var items = (await PollAsync(checkpoint)).Items;

        Assert.Null(items[0].Content);
        Assert.Equal("內文", items[1].Content!.Text);
        Assert.Contains("1 封信的內文轉不出來", _log);
        Assert.Contains(_log, line => line.Contains(nameof(NullReferenceException)));
        Assert.All(_log, line => Assert.DoesNotContain("很怪的信", line));
    }

    [Fact]
    public async Task UnreadableBody_HasNoContent_OthersAreFine()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, "讀不到", isUnreadable: true);
        _mailbox.Deliver("INBOX", Now);

        var items = (await PollAsync(checkpoint)).Items;

        Assert.Null(items[0].Content);
        Assert.Equal("內文", items[1].Content!.Text);
        Assert.Contains("1 封信的內文讀不到", _log);
    }

    [Fact]
    public async Task MailWithoutTextOrAttachments_HasNoContent()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, null);

        Assert.Null(Assert.Single((await PollAsync(checkpoint)).Items).Content);
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("FetchText"));
    }

    [Fact]
    public async Task LongMail_IsTruncated()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var uid = _mailbox.Deliver("INBOX", Now);
        _mailbox.SetBody("INBOX", uid, new string('a', MailContent.NormalBytes + 1));

        var content = Assert.Single((await PollAsync(checkpoint)).Items).Content!;

        Assert.True(content.IsTruncated);
        Assert.Equal(MailContent.NormalBytes, content.Text.Length);
    }

    // 被規則擋掉的信（這裡是已讀的）不抓內文
    [Fact]
    public async Task SkippedMail_IsNotFetched()
    {
        var checkpoint = await PollAndWaitAsync(null);
        var read = _mailbox.Deliver("INBOX", Now, isSeen: true);
        var unread = _mailbox.Deliver("INBOX", Now);

        await PollAsync(checkpoint);

        Assert.Contains(_mailbox.Calls, c => StripConnection(c) == $"GetStructures INBOX {unread}");
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("FetchText") && c.Contains($" {read} "));
    }

    [Fact]
    public async Task MoreThan20Mails_EachGetsOnly32KB()
    {
        var checkpoint = await PollAndWaitAsync(null);
        for (var i = 0; i < MailContent.ManyMails + 1; i++) _mailbox.Deliver("INBOX", Now);

        var result = await PollAsync(checkpoint);

        Assert.Equal(MailContent.ManyMails + 1, result.Items.Count);
        var fetches = _mailbox.Calls.Where(c => c.Contains("FetchText")).ToList();
        Assert.Equal(MailContent.ManyMails + 1, fetches.Count);
        Assert.All(fetches, c => Assert.EndsWith($" {MailContent.CatchUpBytes}", c));
    }

    [Fact]
    public async Task OverTheRoundLimit_LaterMailsHaveNoContent()
    {
        var checkpoint = await PollAndWaitAsync(null);
        for (var i = 0; i < 3; i++) _mailbox.Deliver("INBOX", Now.AddSeconds(i));

        // 每封的內文「內文」是 6 bytes。還剩一封的上限才抓，所以第三封時 12 + 上限 已經超過
        var poller = new MailPoller(_mailbox.Connect(), new MailSettings(Account, [], Open), _time, _log.Add)
        {
            MaxRoundBytes = MailContent.NormalBytes + 11,
        };
        var items = (await poller.PollAsync(checkpoint, CancellationToken.None)).Items;

        Assert.NotNull(items[0].Content);
        Assert.NotNull(items[1].Content);
        Assert.Null(items[2].Content);
        Assert.Equal(2, _mailbox.Calls.Count(c => c.Contains("FetchText")));
    }

    [Fact]
    public async Task MailsInTwoFolders_AskEachFolderOnce()
    {
        _mailbox.AddFolder("專案");
        var checkpoint = await PollAndWaitAsync(null);
        _mailbox.Deliver("INBOX", Now);
        _mailbox.Deliver("INBOX", Now);
        _mailbox.Deliver("專案", Now);

        var items = (await PollAsync(checkpoint)).Items;

        Assert.All(items, item => Assert.NotNull(item.Content));
        Assert.Equal(1, _mailbox.Calls.Count(c => StripConnection(c).StartsWith("GetStructures INBOX ")));
        Assert.Equal(1, _mailbox.Calls.Count(c => StripConnection(c).StartsWith("GetStructures 專案 ")));
    }

    private static string StripConnection(string call) => call[(call.IndexOf(' ') + 1)..];
}
