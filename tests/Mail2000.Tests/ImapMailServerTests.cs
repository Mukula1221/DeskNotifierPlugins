using System.Diagnostics;
using DeskNotifier.Plugins.Mail2000.Imap;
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
