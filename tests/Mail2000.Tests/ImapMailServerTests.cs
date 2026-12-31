using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;
using MailKit.Security;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public sealed class ImapMailServerTests : IDisposable
{
    private readonly FakeImapServer _server = new();
    private readonly List<ImapMailServer> _clients = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _clients.ForEach(c => c.Dispose());
        _server.Dispose();
    }

    private ImapMailServer Create()
    {
        var client = new ImapMailServer(_server.Port, (_, _, _, _) => true);
        _clients.Add(client);
        return client;
    }

    private async Task<ImapMailServer> SignedInAsync()
    {
        var client = Create();
        await client.SignInAsync("127.0.0.1", "amy", "right", Ct);
        return client;
    }

    // 開發工具會去連剛打開的 port，用 http 和 https 各送一次網頁請求，看是不是網站。假主機被佔住的話，這裡的測試會隨機逾時
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FakeServer_StillServesMail_WhenSomethingElseConnectsFirst(bool encrypted)
    {
        using var other = new TcpClient();
        await other.ConnectAsync(IPAddress.Loopback, _server.Port, Ct);
        await using var tls = new SslStream(other.GetStream(), false, (_, _, _, _) => true);
        if (encrypted) await tls.AuthenticateAsClientAsync("localhost");
        Stream stream = encrypted ? tls : other.GetStream();
        await stream.WriteAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray(), Ct);

        await SignedInAsync();

        Assert.DoesNotContain(_server.Commands, command => command.Contains("HTTP"));
    }

    [Fact]
    public async Task WrongPassword_SendsOneSignIn()
    {
        var client = Create();

        await Assert.ThrowsAsync<AuthenticationException>(() => client.SignInAsync("127.0.0.1", "amy", "wrong", Ct));

        Assert.Equal(1, _server.SignInAttempts);
    }

    [Fact]
    public async Task ServerDroppingTheConnectionDuringSignIn_IsUnreachable()
    {
        _server.DropOn = "LOGIN";
        var client = Create();

        var error = await Record.ExceptionAsync(() => client.SignInAsync("127.0.0.1", "amy", "right", Ct));

        Assert.NotNull(error);
        var translated = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error));
        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", translated.Message);
    }

    [Fact]
    public async Task DefaultConstructor_RejectsTheTestCertificate()
    {
        // 公開的建構子固定連 993，連不到假主機。certificateCheck 傳 null 走的是同一套系統預設檢查
        using var client = new ImapMailServer(_server.Port, null);

        await Assert.ThrowsAsync<SslHandshakeException>(() => client.SignInAsync("127.0.0.1", "amy", "right", Ct));

        Assert.Equal(0, _server.SignInAttempts);
    }

    // MimeKit 5.1.0 以前讀這種寄件人，逗號多一倍時間變成四倍（GHSA-37vp-jm53-prgg），一封要 1 秒。寄信的人就做得到。
    // 標頭超過 16 KB 時 MimeKit 整個不讀，所以剛好放在上限以內
    [Fact]
    public async Task SendersWithManyCommas_AreReadQuickly()
    {
        var sender = string.Concat(Enumerable.Repeat("a,", 7_900)) + "x@example.com";
        _server.AddFolder("INBOX").Add([.. Enumerable.Range(1, 20).Select(uid => new FakeMail((uint)uid, "Report", null, sender))]);
        var client = await SignedInAsync();
        var watch = Stopwatch.StartNew();

        Assert.Equal(20, (await client.FetchNewAsync("INBOX", 1, 200, Ct)).Count);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Folders_ComeWithRoleParentAndCanOpen()
    {
        _server.AddFolder("INBOX");
        _server.AddFolder("Trash", @"\Trash");
        _server.AddFolder("專案", @"\Noselect");
        _server.AddFolder("專案/客戶A");
        var client = await SignedInAsync();

        var folders = await client.ListFoldersAsync(Ct);

        Assert.Equal(4, folders.Count);
        Assert.Contains(new MailFolder("INBOX", "INBOX", null, FolderRole.Inbox, true), folders);
        Assert.Contains(new MailFolder("Trash", "Trash", null, FolderRole.Trash, true), folders);
        Assert.Contains(new MailFolder("專案", "專案", null, FolderRole.Normal, false), folders);
        Assert.Contains(new MailFolder("專案/客戶A", "客戶A", "專案", FolderRole.Normal, true), folders);
    }

    [Fact]
    public async Task Folders_UnderInboxPrefix_KeepTheirSystemRoles()
    {
        _server.Separator = ".";
        _server.AddFolder("INBOX");
        _server.AddFolder("INBOX.Trash", @"\Trash");
        _server.AddFolder("INBOX.客戶A");
        var client = await SignedInAsync();

        var folders = await client.ListFoldersAsync(Ct);

        Assert.Contains(new MailFolder("INBOX.Trash", "Trash", "INBOX", FolderRole.Trash, true), folders);
        Assert.Contains(new MailFolder("INBOX.客戶A", "客戶A", "INBOX", FolderRole.Normal, true), folders);
    }

    [Fact]
    public async Task FetchNew_IgnoresTheOldMailThatImapReturnsForStar()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(99));
        var client = await SignedInAsync();

        var mails = await client.FetchNewAsync("INBOX", 100, 200, Ct);

        Assert.Empty(mails);
        // 要真的送出「100:*」，假主機才會回傳 UID 99，上面的 Empty 才證明有濾掉
        Assert.Contains(_server.Commands, c => c.StartsWith("UID FETCH 100:* ", StringComparison.Ordinal));
    }

    // 改完馬上關掉資料夾，之後讀信又是用唯讀（EXAMINE）打開
    [Fact]
    public async Task SetSeen_SelectsStoresAndCloses()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(5), new FakeMail(6));
        var client = await SignedInAsync();

        Assert.True(await client.SetSeenAsync("INBOX", 1, [5, 6], true, Ct));
        Assert.True(await client.SetSeenAsync("INBOX", 1, [6], false, Ct));
        Assert.False(await client.SetSeenAsync("INBOX", 2, [5], true, Ct));
        await client.GetStatesAsync("INBOX", [5], Ct);

        var commands = _server.Commands.ToList();
        Assert.Contains(@"UID STORE 5:6 +FLAGS.SILENT (\Seen)", commands);
        Assert.Contains(@"UID STORE 6 -FLAGS.SILENT (\Seen)", commands);
        Assert.Equal(2, commands.Count(c => c.StartsWith("UID STORE ", StringComparison.Ordinal)));
        Assert.True(commands.FindLastIndex(c => c.StartsWith("EXAMINE ", StringComparison.Ordinal)) > commands.FindLastIndex(c => c.StartsWith("SELECT ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Identify_GivesTheHashOfEachLiveMail()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(5, MessageId: "a@example.com"), new FakeMail(6, MessageId: "b@example.com", Deleted: true), new FakeMail(7), new FakeMail(8, MessageId: "c@example.com"));
        var client = await SignedInAsync();

        var found = await client.IdentifyAsync("INBOX", 1, [5, 6, 7, 99], Ct);
        Assert.Equal([(5u, MailRules.HashMessageId("a@example.com")), (7u, null)], found!.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)));

        // 從某個位置之後的，找剛複製過來的用
        found = await client.IdentifySinceAsync("INBOX", new FolderPosition(1, 7), Ct);
        Assert.Equal([(7u, null), (8u, MailRules.HashMessageId("c@example.com"))], found!.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)));
        Assert.Empty((await client.IdentifySinceAsync("INBOX", new FolderPosition(1, 9), Ct))!);

        Assert.Null(await client.IdentifyAsync("INBOX", 2, [5], Ct));
        Assert.Null(await client.IdentifySinceAsync("INBOX", new FolderPosition(2, 7), Ct));
        Assert.Null(await client.IdentifyAsync("沒有這個", 1, [5], Ct));
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("SELECT ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CopyThenDelete_MovesOnlyThoseMails()
    {
        var project = _server.AddFolder("專案").Add(new FakeMail(3, MessageId: "a@example.com", Seen: true), new FakeMail(5, MessageId: "b@example.com"), new FakeMail(9, MessageId: "c@example.com"));
        var trash = _server.AddFolder("回收筒", @"\Trash").Add(new FakeMail(20, MessageId: "old@example.com"));
        var client = await SignedInAsync();

        Assert.True(await client.CopyAsync("專案", 1, [3, 9], "回收筒", Ct));
        Assert.Equal([(20u, "old@example.com", false), (21u, "a@example.com", true), (22u, "c@example.com", false)], trash.Mails.Select(m => (m.Uid, m.MessageId!, m.Seen)));
        Assert.Equal(3, project.Mails.Count);

        Assert.True(await client.DeleteAsync("專案", 1, [3, 9], _ => Assert.Fail("沒有別的信標成刪除"), Ct));
        Assert.Equal([5u], project.Mails.Select(m => m.Uid));
        Assert.Equal(3, trash.Mails.Count);

        // 之後讀信又回到唯讀
        await client.GetStatesAsync("專案", [5], Ct);
        Assert.StartsWith("EXAMINE ", _server.Commands.Last(c => c.StartsWith("EXAMINE ", StringComparison.Ordinal) || c.StartsWith("SELECT ", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    // 主機只會把整個資料夾標成刪除的都清掉，使用者自己標的不能跟著不見
    [Fact]
    public async Task Delete_KeepsOtherMailsMarkedDeleted_AndSaysWhichBeforeTouchingThem()
    {
        var inbox = _server.AddFolder("INBOX").Add(new FakeMail(1, Deleted: true), new FakeMail(2), new FakeMail(3, Deleted: true), new FakeMail(4));
        var client = await SignedInAsync();
        IReadOnlyList<uint>? told = null;

        Assert.True(await client.DeleteAsync("INBOX", 1, [2], uids =>
        {
            told = uids;
            Assert.Equal([true, false, true, false], inbox.Mails.Select(m => m.Deleted));
        }, Ct));

        Assert.Equal([1u, 3u], told!);
        Assert.Equal([(1u, true), (3u, true), (4u, false)], inbox.Mails.Select(m => (m.Uid, m.Deleted)));
    }

    [Fact]
    public async Task Delete_CutOffWhileClearing_CanPutTheMarksBack()
    {
        var inbox = _server.AddFolder("INBOX").Add(new FakeMail(1, Deleted: true), new FakeMail(2));
        var client = await SignedInAsync();
        _server.DropAfter = "EXPUNGE";
        IReadOnlyList<uint> told = [];

        await Assert.ThrowsAnyAsync<Exception>(() => client.DeleteAsync("INBOX", 1, [2], uids => told = uids, Ct));
        Assert.Equal([(1u, false)], inbox.Mails.Select(m => (m.Uid, m.Deleted)));

        var again = await SignedInAsync();
        await again.MarkDeletedAsync("INBOX", 1, told, Ct);
        Assert.Equal([(1u, true)], inbox.Mails.Select(m => (m.Uid, m.Deleted)));

        // 重建過的資料夾，編號是別的信
        inbox.UidValidity = 2;
        inbox.Mails[0] = inbox.Mails[0] with { Deleted = false };
        await again.MarkDeletedAsync("INBOX", 1, told, Ct);
        Assert.False(inbox.Mails[0].Deleted);
    }

    [Fact]
    public async Task CopyAndDelete_RefusedOrRebuilt_ChangeNothing()
    {
        var inbox = _server.AddFolder("INBOX").Add(new FakeMail(1));
        var trash = _server.AddFolder("回收筒");
        var client = await SignedInAsync();

        Assert.False(await client.CopyAsync("INBOX", 2, [1], "回收筒", Ct));
        Assert.False(await client.CopyAsync("INBOX", 1, [1], "沒有這個", Ct));
        Assert.False(await client.CopyAsync("沒有這個", 1, [1], "回收筒", Ct));
        trash.CopyRefused = true;
        Assert.False(await client.CopyAsync("INBOX", 1, [1], "回收筒", Ct));
        Assert.False(await client.DeleteAsync("INBOX", 2, [1], _ => { }, Ct));
        Assert.False(await client.DeleteAsync("沒有這個", 1, [1], _ => { }, Ct));

        Assert.Equal([(1u, false)], inbox.Mails.Select(m => (m.Uid, m.Deleted)));
        Assert.Empty(trash.Mails);
    }

    // 公司公告信的主旨直接放 big5 的 byte，沒有用 =?big5?B?...?= 標明。MailKit 會當成 iso-8859-1，變成「¡iMIS¤½§i¡j」
    [Fact]
    public async Task FetchNew_ReadsUndeclaredBig5SubjectAndSenderName()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(1, Subject: "【MIS公告】Vitals ESP 停機通知", FromName: "資訊處", HeaderCharset: "big5"));
        var client = await SignedInAsync();

        var mail = Assert.Single(await client.FetchNewAsync("INBOX", 1, 10, Ct));

        Assert.Equal("【MIS公告】Vitals ESP 停機通知", mail.Subject);
        Assert.Equal("資訊處", mail.FromName);
        Assert.Equal("amy@example.com", mail.FromAddress);
    }

    [Fact]
    public async Task FetchNew_KeepsUtf8AndEncodedWordHeaders()
    {
        _server.AddFolder("INBOX").Add(
            new FakeMail(1, Subject: "測試環境好了", FromName: "王小明", HeaderCharset: "UTF-8"),
            new FakeMail(2, Subject: "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("café 菜單")) + "?=", FromName: "Amy"));
        var client = await SignedInAsync();

        var mails = await client.FetchNewAsync("INBOX", 1, 10, Ct);

        Assert.Equal(["測試環境好了", "café 菜單"], mails.Select(m => m.Subject));
        Assert.Equal(["王小明", "Amy"], mails.Select(m => m.FromName));
    }

    [Fact]
    public async Task Folders_HaveTheRightParentWhenTheServerListsChildrenFirst()
    {
        _server.ListsInReverse = true;
        _server.AddFolder("INBOX");
        _server.AddFolder("專案", @"\Noselect");
        _server.AddFolder("專案/客戶A");
        _server.AddFolder("專案/客戶A/2026");
        var client = await SignedInAsync();
        var listsBefore = _server.Commands.Count(c => c.StartsWith("LIST", StringComparison.Ordinal));

        var folders = await client.ListFoldersAsync(Ct);

        Assert.Equal(4, folders.Count);
        Assert.Contains(new MailFolder("專案", "專案", null, FolderRole.Normal, false), folders);
        Assert.Contains(new MailFolder("專案/客戶A", "客戶A", "專案", FolderRole.Normal, true), folders);
        Assert.Contains(new MailFolder("專案/客戶A/2026", "2026", "專案/客戶A", FolderRole.Normal, true), folders);
        Assert.Equal(1, _server.Commands.Count(c => c.StartsWith("LIST", StringComparison.Ordinal)) - listsBefore);
    }

    [Fact]
    public async Task Folders_InAnInboxPrefixNamespace_StillIncludeTheInbox()
    {
        _server.NamespacePrefix = "INBOX.";
        _server.Separator = ".";
        _server.AddFolder("INBOX");
        _server.AddFolder("INBOX.Trash", @"\Trash");
        _server.AddFolder("INBOX.專案");
        var client = await SignedInAsync();

        var folders = await client.ListFoldersAsync(Ct);

        Assert.Equal(3, folders.Count);
        Assert.Contains(new MailFolder("INBOX", "INBOX", null, FolderRole.Inbox, true), folders);
        Assert.Contains(new MailFolder("INBOX.Trash", "Trash", "INBOX", FolderRole.Trash, true), folders);
        Assert.Contains(new MailFolder("INBOX.專案", "專案", "INBOX", FolderRole.Normal, true), folders);
    }

    [Theory]
    [InlineData("EXAMINE")]
    [InlineData("STATUS")]
    public async Task ServerThatStopsAnswering_BecomesUnreachable(string silentOn)
    {
        _server.AddFolder("INBOX").AddRange(1, 3);
        var client = await SignedInAsync();
        client.TimeoutMilliseconds = 500;
        _server.GoSilentOn = silentOn;

        var error = await Record.ExceptionAsync(() => silentOn == "EXAMINE"
            ? client.FetchNewAsync("INBOX", 1, 10, Ct)
            : client.GetPositionAsync("INBOX", Ct));

        // MailKit 5 的非同步讀取逾時，丟的是 IOException，裡面包 TimeoutException
        Assert.IsType<IOException>(error);
        Assert.IsType<TimeoutException>(error.InnerException);
        var translated = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error));
        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", translated.Message);
    }

    [Fact]
    public async Task CancelledByTheCaller_StaysACancellation()
    {
        _server.AddFolder("INBOX").AddRange(1, 3);
        var client = await SignedInAsync();
        _server.GoSilentOn = "EXAMINE";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(300);

        var error = await Record.ExceptionAsync(() => client.FetchNewAsync("INBOX", 1, 10, cts.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Null(MailErrors.Translate(error!));
    }

    [Fact]
    public async Task FetchNew_ReturnsAtMostTheNewestLimit()
    {
        _server.AddFolder("INBOX").AddRange(100, 350);
        var client = await SignedInAsync();

        var mails = await client.FetchNewAsync("INBOX", 100, 200, Ct);

        Assert.Equal(Enumerable.Range(151, 200).Select(i => (uint)i), mails.Select(m => m.Uid));
    }

    [Fact]
    public async Task FetchNew_ReturnsOnlyUidsFromTheStartingPoint()
    {
        _server.AddFolder("INBOX").AddRange(1, 10);
        var client = await SignedInAsync();

        var mails = await client.FetchNewAsync("INBOX", 8, 200, Ct);

        Assert.Equal<uint>([8, 9, 10], mails.Select(m => m.Uid));
    }

    [Fact]
    public async Task FetchNew_ReadsEnvelopeInternalDateAndFlags()
    {
        var sent = new DateTimeOffset(2026, 12, 7, 9, 30, 0, TimeSpan.FromHours(8));
        var received = new DateTimeOffset(2026, 12, 7, 9, 31, 0, TimeSpan.FromHours(8));
        _server.AddFolder("INBOX").Add(
            new FakeMail(5, "Report", "Amy", "amy@example.com", "<m5@example.com>", sent, received, Seen: true),
            new FakeMail(6, null, null, null, null, null, received, Deleted: true));
        var client = await SignedInAsync();

        var mails = await client.FetchNewAsync("INBOX", 1, 200, Ct);

        Assert.Equal(
            new MailSummary(5, "m5@example.com", "Amy", "amy@example.com", "Report", sent, received, true, false),
            mails[0]);
        Assert.Equal(new MailSummary(6, null, null, null, null, null, received, false, true), mails[1]);
    }

    [Fact]
    public async Task GetPosition_ReadsUidValidityAndUidNext()
    {
        var folder = _server.AddFolder("INBOX").AddRange(1, 5);
        folder.UidValidity = 77;
        var client = await SignedInAsync();

        Assert.Equal(new FolderPosition(77, 6), await client.GetPositionAsync("INBOX", Ct));
    }

    [Fact]
    public async Task UnreachableFolder_ThrowsFolderUnavailable()
    {
        _server.AddFolder("專案", @"\Noselect");
        var client = await SignedInAsync();

        var fetch = await Assert.ThrowsAsync<FolderUnavailableException>(() => client.FetchNewAsync("專案", 1, 10, Ct));
        var position = await Assert.ThrowsAsync<FolderUnavailableException>(() => client.GetPositionAsync("不存在", Ct));

        Assert.Equal("專案", fetch.Folder);
        Assert.Equal("不存在", position.Folder);
    }

    [Fact]
    public async Task ReadingNeverChangesTheMailbox()
    {
        _server.AddFolder("INBOX").AddRange(1, 5);
        _server.AddFolder("Trash", @"\Trash").AddRange(1, 2);
        var client = await SignedInAsync();

        await client.ListFoldersAsync(Ct);
        await client.GetPositionAsync("Trash", Ct);
        await client.FetchNewAsync("INBOX", 1, 200, Ct);
        await client.FetchNewAsync("INBOX", 1, 200, Ct);
        await client.GetStatesAsync("INBOX", [1, 2, 99], Ct);
        await client.GetStatesAsync("不存在", [1], Ct);

        Assert.Contains(_server.Commands, c => c.StartsWith("EXAMINE"));
        // 抓主旨和寄件者的原始標頭要用 BODY.PEEK，不帶 PEEK 的 BODY[ 會把信標成已讀
        Assert.Contains(_server.Commands, c => c.Contains("BODY.PEEK[HEADER.FIELDS (SUBJECT FROM)]"));
        string[] forbidden = ["SELECT", "STORE", "COPY", "MOVE", "EXPUNGE", "BODY["];
        Assert.All(_server.Commands, command => Assert.DoesNotContain(forbidden, word => command.Contains(word)));
    }

    [Fact]
    public async Task Folders_LeaveOutFoldersSharedByOthers()
    {
        _server.SharedPrefix = "shared/";
        _server.AddFolder("INBOX");
        _server.AddFolder("專案");
        _server.AddFolder("shared/團隊");
        var client = await SignedInAsync();

        var folders = await client.ListFoldersAsync(Ct);

        Assert.Equal(["INBOX", "專案"], folders.Select(f => f.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task FolderThatRefusesFetch_IsSkippedLikeOneThatCannotOpen()
    {
        _server.AddFolder("專案").Add(new FakeMail(1)).FetchRefused = true;
        var client = await SignedInAsync();

        var fetch = await Assert.ThrowsAsync<FolderUnavailableException>(() => client.FetchNewAsync("專案", 1, 10, Ct));
        var states = await client.GetStatesAsync("專案", [1], Ct);

        Assert.Equal("專案", fetch.Folder);
        Assert.Null(states);
    }

    [Fact]
    public async Task GetPosition_OfTheOpenFolder_DoesNotStatusIt()
    {
        _server.AddFolder("INBOX").AddRange(1, 3);
        var client = await SignedInAsync();
        await client.FetchNewAsync("INBOX", 1, 10, Ct);
        var before = _server.Commands.Count;

        var position = await client.GetPositionAsync("INBOX", Ct);

        Assert.Equal(new FolderPosition(1, 4), position);
        var after = _server.Commands.Skip(before).ToList();
        Assert.DoesNotContain(after, c => c.StartsWith("STATUS"));
        Assert.Contains(after, c => c.StartsWith("EXAMINE"));
        string[] forbidden = ["SELECT", "STORE", "COPY", "MOVE", "EXPUNGE", "CLOSE"];
        Assert.All(_server.Commands, command => Assert.DoesNotContain(forbidden, word => command.Contains(word)));
    }

    [Fact]
    public async Task GetStates_OfAMissingFolder_ReturnsNull()
    {
        _server.AddFolder("INBOX");
        var client = await SignedInAsync();

        Assert.Null(await client.GetStatesAsync("不存在", [1], Ct));
    }

    [Fact]
    public async Task GetStates_LeavesOutUidsThatAreGone()
    {
        var folder = _server.AddFolder("INBOX");
        folder.UidValidity = 9;
        folder.Add(new FakeMail(1, Seen: true), new FakeMail(2, Deleted: true), new FakeMail(4));
        var client = await SignedInAsync();

        var states = await client.GetStatesAsync("INBOX", [1, 2, 3, 4], Ct);

        Assert.NotNull(states);
        Assert.Equal(9u, states.UidValidity);
        Assert.Equal(
            new Dictionary<uint, MailState>
            {
                [1] = new(true, false),
                [2] = new(false, true),
                [4] = new(false, false),
            },
            states.States);
    }

    [Fact]
    public async Task Dispose_ReturnsWithoutWaitingForTheServer()
    {
        _server.AddFolder("INBOX");
        var client = await SignedInAsync();
        _server.IsSilent = true;

        var watch = Stopwatch.StartNew();
        client.Dispose();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Dispose 花了 {watch.Elapsed}");
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("LOGOUT"));
    }

    [Fact]
    public async Task SignOut_SendsLogout()
    {
        var client = await SignedInAsync();

        await client.SignOutAsync(Ct);

        Assert.Contains(_server.Commands, c => c.StartsWith("LOGOUT"));
    }

    [Fact]
    public async Task SignOut_GivesUpAfterFiveSeconds()
    {
        var client = await SignedInAsync();
        _server.IsSilent = true;

        var watch = Stopwatch.StartNew();
        await client.SignOutAsync(Ct);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(7), $"SignOut 花了 {watch.Elapsed}");
    }

    // 比一次抓的還大，要接起來。剛好整除的時候，最後一段是空的
    [Theory, InlineData(1_000_000), InlineData(1000), InlineData(0), InlineData(393_216)]
    public async Task Attachment_IsDecoded_PieceByPiece(int size)
    {
        var bytes = new byte[size];
        new Random(1).NextBytes(bytes);
        var body = FakePart.Multi("MIXED", FakePart.Text("內文"), new FakePart("APPLICATION", "PDF", Convert.ToBase64String(bytes), "BASE64", Disposition: "ATTACHMENT", FileName: "a.pdf", Md5: "nhB9nTcrtoJr2B01QqQZ1g=="));
        _server.AddFolder("INBOX").Add(new FakeMail(1, Body: body));
        var client = await SignedInAsync();
        var attachment = Assert.Single((await client.GetStructuresAsync("INBOX", [1], Ct))![1].Attachments);
        Assert.Equal("9e107d9d372bb6826bd81d3542a419d6", attachment.Md5);
        using var file = new MemoryStream();

        Assert.True(await client.SaveAttachmentAsync(new TrackedMail("INBOX", 1, 1), attachment.Section, attachment.TransferEncoding, file, Ct));

        Assert.Equal(bytes, file.ToArray());
    }

    // 標準規定文字檔的 MD5 要先把換行換成 CRLF 再算，和存下來的檔案不一定一樣，拿去比對會誤會檔案被換過
    [Theory, InlineData("TEXT", "CSV", null), InlineData("APPLICATION", "PDF", "9e107d9d372bb6826bd81d3542a419d6")]
    public async Task Md5_IsOnlyTakenFromFilesThatAreNotText(string type, string subtype, string? expected)
    {
        var body = FakePart.Multi("MIXED", FakePart.Text("內文"), new FakePart(type, subtype, "YQ==", "BASE64", Disposition: "ATTACHMENT", FileName: "a.dat", Md5: "nhB9nTcrtoJr2B01QqQZ1g=="));
        _server.AddFolder("INBOX").Add(new FakeMail(1, Body: body));
        var client = await SignedInAsync();

        Assert.Equal(expected, Assert.Single((await client.GetStructuresAsync("INBOX", [1], Ct))![1].Attachments).Md5);
    }

    [Fact]
    public async Task Attachment_OfAMissingOrRebuiltFolder_WritesNothing()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(1));
        var client = await SignedInAsync();
        using var file = new MemoryStream();

        Assert.False(await client.SaveAttachmentAsync(new TrackedMail("INBOX", 1, 99), "1", null, file, Ct));
        Assert.False(await client.SaveAttachmentAsync(new TrackedMail("INBOX", 7, 1), "1", null, file, Ct));
        Assert.False(await client.SaveAttachmentAsync(new TrackedMail("不存在", 1, 1), "1", null, file, Ct));
        Assert.Equal(0, file.Length);
    }

    [Fact]
    public async Task Find_UsesTheMessageId()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(3, MessageId: "<a@example.com>"), new FakeMail(4, MessageId: "<b@example.com>"), new FakeMail(5, MessageId: "<x.a@example.com>"));
        var client = await SignedInAsync();

        Assert.Equal([new TrackedMail("INBOX", 1, 3)], await client.FindAsync("INBOX", "a@example.com", Ct));
        Assert.Empty(await client.FindAsync("INBOX", "c@example.com", Ct));
        Assert.Empty(await client.FindAsync("不存在", "a@example.com", Ct));
    }

    [Fact]
    public async Task Structures_PickHtmlOverPlain_AndListOnlyRealAttachments()
    {
        var body = FakePart.Multi(
            "MIXED",
            FakePart.Multi("ALTERNATIVE", FakePart.Text("純文字"), FakePart.Text("<p>網頁</p>", "HTML")),
            FakePart.File("APPLICATION", "PDF", "報表.pdf", 3000),
            FakePart.File("IMAGE", "PNG", "logo.png", 100, disposition: "INLINE"));
        var related = FakePart.Multi(
            "ALTERNATIVE",
            FakePart.Text("純文字"),
            FakePart.Multi("RELATED", FakePart.Text("<p>網頁<img src=\"cid:logo\"></p>", "HTML"), FakePart.File("IMAGE", "PNG", "logo.png", 100, disposition: "INLINE")));
        var htmlFile = FakePart.Multi("MIXED", FakePart.Text("純文字"), FakePart.File("TEXT", "HTML", "說明.html", 300));
        _server.AddFolder("INBOX").Add(
            new FakeMail(1, Body: body), new FakeMail(2, Body: FakePart.Text("<p>只有網頁</p>", "HTML")), new FakeMail(3),
            new FakeMail(4, Body: related), new FakeMail(5, Body: htmlFile));
        var client = await SignedInAsync();

        var structures = await client.GetStructuresAsync("INBOX", [1, 2, 3, 4, 5, 99], Ct);

        Assert.NotNull(structures);
        Assert.Equal([1u, 2u, 3u, 4u, 5u], structures.Keys.Order());
        Assert.Equal(new MailTextPart("1.2", true, "UTF-8", "BASE64", body.Children![0].Children![1].Wire.Length), structures[1].Text);
        Assert.Equal([new MailAttachment("報表.pdf", 3000) { Section = "2", TransferEncoding = "BASE64" }], structures[1].Attachments);
        Assert.Equal(("TEXT", true), (structures[2].Text!.Section, structures[2].Text!.IsHtml));
        Assert.Empty(structures[2].Attachments);
        Assert.Equal(("TEXT", false), (structures[3].Text!.Section, structures[3].Text!.IsHtml));
        Assert.Equal(("2.1", true), (structures[4].Text!.Section, structures[4].Text!.IsHtml));

        // 附加的 .html 檔是附件，不是內文
        Assert.Equal(("1", false), (structures[5].Text!.Section, structures[5].Text!.IsHtml));
        Assert.Equal([new MailAttachment("說明.html", 300) { Section = "2", TransferEncoding = "BASE64" }], structures[5].Attachments);
    }

    [Theory]
    [InlineData("BASE64", "UTF-8")]
    [InlineData("QUOTED-PRINTABLE", "UTF-8")]
    [InlineData("BASE64", "big5")]
    public async Task FetchText_DecodesTheTransferEncodingAndCharset(string encoding, string charset)
    {
        const string text = "測試環境好了，可以看了\r\n第二行";
        var part = FakePart.Text(text, charset: charset, encoding: encoding);
        _server.AddFolder("INBOX").Add(new FakeMail(1, Body: part));
        var client = await SignedInAsync();
        var structure = (await client.GetStructuresAsync("INBOX", [1], Ct))![1];

        var fetched = await client.FetchTextAsync("INBOX", 1, structure.Text!, 256 * 1024, Ct);

        Assert.NotNull(fetched);
        Assert.Equal(text, fetched.Text);
        Assert.Equal(part.Wire.Length, fetched.Bytes);
    }

    [Theory]
    [InlineData("big5")]
    [InlineData("UTF-8")]
    public void Decode_TextWithoutCharset_TriesUtf8ThenBig5(string actual)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "各位同仁好，Vitals ESP 將停機維護";
        var raw = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.GetEncoding(actual).GetBytes(text)));

        var decoded = ImapMailServer.Decode(raw, new MailTextPart("1", false, null, "BASE64", raw.Length));

        Assert.Equal(text, decoded);
    }

    // 只抓開頭，而且用 BODY.PEEK，不會把信標成已讀
    [Fact]
    public async Task FetchText_TakesOnlyTheStart_WithPeek()
    {
        var part = FakePart.Text(new string('字', 5000));
        _server.AddFolder("INBOX").Add(new FakeMail(1, Body: part));
        var client = await SignedInAsync();
        var structure = (await client.GetStructuresAsync("INBOX", [1], Ct))![1];

        var fetched = await client.FetchTextAsync("INBOX", 1, structure.Text!, 1000, Ct);

        Assert.NotNull(fetched);
        Assert.Equal(1000, fetched.Bytes);
        Assert.StartsWith(new string('字', 200), fetched.Text);
        Assert.True(structure.Text!.Octets > fetched.Bytes);
        Assert.Contains(_server.Commands, c => c.Contains("BODY.PEEK[TEXT]<0.1000>"));
        string[] forbidden = ["SELECT", "STORE", "COPY", "MOVE", "EXPUNGE", "BODY[TEXT]"];
        Assert.All(_server.Commands, command => Assert.DoesNotContain(forbidden, word => command.Contains(word)));
    }

    [Fact]
    public async Task FetchText_Refused_IsNull_AndStructuresOfAMissingFolder_AreNull()
    {
        _server.AddFolder("INBOX").Add(new FakeMail(1, BodyRefused: true));
        var client = await SignedInAsync();
        var structure = (await client.GetStructuresAsync("INBOX", [1], Ct))![1];

        Assert.Null(await client.FetchTextAsync("INBOX", 1, structure.Text!, 1000, Ct));
        Assert.Null(await client.GetStructuresAsync("不存在", [1], Ct));
    }

    [Fact]
    public void Decode_UnknownCharset_IsUtf8_AndBrokenBytesBecomeReplacementCharacters()
    {
        var part = new MailTextPart("1", false, "x-不存在", "8bit", 4);

        Assert.Equal("ok�", ImapMailServer.Decode([(byte)'o', (byte)'k', 0xE6, 0xB8], part));
    }
}
