using System.Diagnostics;
using DeskNotifier.Plugins.Mail2000.Imap;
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

    [Fact]
    public async Task WrongPassword_SendsOneSignIn()
    {
        var client = Create();

        await Assert.ThrowsAsync<AuthenticationException>(() => client.SignInAsync("127.0.0.1", "amy", "wrong", Ct));

        Assert.Equal(1, _server.SignInAttempts);
    }

    [Fact]
    public async Task ServerDroppingTheConnectionDuringSignIn_IsNotReportedAsNotAMailServer()
    {
        _server.DropOn = "LOGIN";
        var client = Create();

        var error = await Record.ExceptionAsync(() => client.SignInAsync("127.0.0.1", "amy", "right", Ct));

        Assert.NotNull(error);
        var translated = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error, duringConnect: true));
        Assert.Equal("連不到信箱主機，請確認網址，或有沒有連上公司網路", translated.Message);
    }

    [Fact]
    public async Task DefaultConstructor_RejectsTheTestCertificate()
    {
        // 公開的建構子固定連 993，連不到假主機。certificateCheck 傳 null 走的是同一套系統預設檢查
        using var client = new ImapMailServer(_server.Port, null);

        await Assert.ThrowsAsync<SslHandshakeException>(() => client.SignInAsync("127.0.0.1", "amy", "right", Ct));

        Assert.Equal(0, _server.SignInAttempts);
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
        var translated = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error, duringConnect: false));
        Assert.Equal("連不到信箱主機，請確認網址，或有沒有連上公司網路", translated.Message);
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
        Assert.Null(MailErrors.Translate(error!, duringConnect: false));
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
        string[] forbidden = ["SELECT", "STORE", "COPY", "MOVE", "EXPUNGE", "BODY[", "BODY.PEEK["];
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
}
