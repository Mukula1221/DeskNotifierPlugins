using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.Plugins.Mail.SignIn;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using MailKit.Security;

namespace DeskNotifier.Plugins.Email.Tests;

/// <summary>Outlook：只收通行碼。沒有真的信箱可以測，主機的樣子照微軟的文件，和 2027-01-01 沒有登入時問到的。</summary>
public class OutlookTests
{
    private const string Token = "eyJ0b2tlbg";

    private readonly Bench _bench = new Bench { Secrets = new() { ["outlookSignIn"] = Token, ["gmailPassword"] = "gmail-secret" } }
        .Set("service", "outlook").Set("outlookClient", "12345678-90ab-cdef-1234-567890abcdef").Set("account", "ming@outlook.com");

    private static Dictionary<string, SettingField> Fields => new EmailPlugin().Fields.ToDictionary(f => f.Key);

    [Fact]
    public void Fields_SignInWithTheBrowser()
    {
        var signIn = Fields["outlookSignIn"];

        Assert.True(signIn is { Kind: FieldKind.Secret, IsRequired: true, Label: "Microsoft 帳號" });
        Assert.Equal("https://login.microsoftonline.com/common/oauth2/v2.0/authorize", signIn.SignIn!.AuthorizeAddress.AbsoluteUri);
        Assert.Equal("https://login.microsoftonline.com/common/oauth2/v2.0/token", signIn.SignIn.TokenAddress.AbsoluteUri);
        Assert.Equal(["https://outlook.office.com/IMAP.AccessAsUser.All", "offline_access"], signIn.SignIn.Scopes);
        Assert.Equal(("outlookClient", "account"), (signIn.SignIn.ClientIdKey, signIn.SignIn.AccountKey));
        Assert.True(Fields["outlookClient"] is { Kind: FieldKind.Text, IsRequired: true, IsIdentity: true });
    }

    // 使用者要照著做，少一步就登入不了
    [Fact]
    public void Steps_SayWhatToSetUp()
    {
        Assert.Equal(
        [
            "用個人的 Microsoft 帳號登入 entra.microsoft.com。說沒有目錄的話，先申請 Azure 免費帳號。",
            "選「應用程式註冊」→「新增註冊」，名稱填 Desk Notifier。",
            "「支援的帳戶類型」選「任何 Entra ID 租戶 + 個人 Microsoft 帳戶」。",
            "「重新導向 URI」選「公用用戶端/原生」，填 http://localhost，按「註冊」。",
            "把「應用程式 (用戶端) 識別碼」貼到這裡。",
        ], Fields["outlookClient"].Steps);
        Assert.Equal(
        [
            "打開 Outlook 網頁版的「設定」→「郵件」→「轉寄和 IMAP」。",
            "打開「允許裝置和應用程式使用 IMAP」，按「儲存」。",
            "回到這裡按「用瀏覽器登入」，登入後同意讓 Desk Notifier 讀信。",
        ], Fields["outlookSignIn"].Steps);
    }

    [Fact]
    public async Task SignsIn_WithTheToken_AndNothingElse()
    {
        await _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None);

        var server = Assert.Single(_bench.Mailbox.Connections);
        Assert.Equal(("outlook.office365.com", "ming@outlook.com", ""), server.SignedInWith);
        Assert.Equal([993], _bench.Ports);
    }

    [Fact]
    public async Task RefusedSignIn_SaysWhatToCheck()
    {
        _bench.Mailbox.OnConnect = s => s.Fail("SignIn", new AuthenticationException("AUTHENTICATE failed."));

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None));

        Assert.Equal("Outlook 不收這次登入，請確認登入的帳號和上面填的一樣，而且 Outlook 網頁版打開了 IMAP", error.Message);
        Assert.Equal(1, _bench.Mailbox.SignIns);
    }

    [Theory]
    [InlineData("ming@outlook.com", "https://outlook.live.com/mail/")]
    [InlineData("ming@Hotmail.com", "https://outlook.live.com/mail/")]
    [InlineData("ming@live.com.tw", "https://outlook.live.com/mail/")]
    [InlineData("ming@msn.com", "https://outlook.live.com/mail/")]
    [InlineData("ming@example.com", "https://outlook.office.com/mail/")]
    public async Task OpenUri_IsTheRightWebsite(string account, string expected)
    {
        _bench.Set("account", account);
        var checkpoint = (await _bench.RunAsync()).Checkpoint;
        _bench.Mailbox.Deliver("INBOX", _bench.Now);

        Assert.Equal(expected, Assert.Single((await _bench.RunAsync(checkpoint: checkpoint)).Items).OpenUri.AbsoluteUri);
    }

    // 主機登入前沒有說會標記號，所以中英文的名稱都要認得
    [Theory]
    [InlineData("Deleted", "Junk", "Sent", "Drafts")]
    [InlineData("Deleted Items", "Junk Email", "Sent Items", "Drafts")]
    [InlineData("刪除的郵件", "垃圾郵件", "寄件備份", "草稿")]
    public void SystemFolders_AreKnownByName(string trash, string junk, string sent, string drafts)
    {
        MailFolder Folder(string name, FolderRole role = FolderRole.Normal) => new(name, name, null, role, true);
        MailFolder[] all = [Folder("INBOX", FolderRole.Inbox), Folder(drafts), Folder(sent), Folder(trash), Folder(junk), Folder("Outbox"), Folder("寄件匣"), Folder("Conversation History"), Folder("Notes"), Folder("專案")];
        var rules = Services.MailServices.Of("outlook").Folders;

        Assert.Equal(["INBOX", "專案"], FolderSelection.Watched(all, [], rules).Select(f => f.FullName));
        Assert.Equal(trash, FolderSelection.Trash(all, rules)?.FullName);
        Assert.Equal(junk, FolderSelection.Junk(all, rules)?.FullName);
    }

    [Theory, InlineData("outlook.office365.com"), InlineData("imap-mail.outlook.com:993")]
    public async Task OtherService_PointsToOutlook(string host)
    {
        _bench.Set("service", "other").Set("host", host);
        Assert.Equal("請在「信箱服務」選 Outlook", (await Assert.ThrowsAsync<PluginSignInException>(() => _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None))).Message);
        Assert.Empty(_bench.Mailbox.Connections);
    }

    // 清單上方的「打開網頁」
    [Fact]
    public void Choices_HaveTheirWebsites() => Assert.Equal(
        ["https://mail.google.com/mail/", "https://www.icloud.com/mail", "https://mail.yahoo.com/", "https://outlook.live.com/mail/", null],
        Fields["service"].Choices.Select(c => c.Website?.AbsoluteUri));

    /// <summary>真的收信程式接假的 Outlook 主機：收信、移到刪除的郵件、移回來。</summary>
    [Fact]
    public async Task ReceivesAndMoves_OnAHostThatOnlyTakesTokens()
    {
        using var server = new FakeImapServer { Token = Token, LacksPasswordSignIn = true };
        var inbox = server.AddFolder("INBOX");
        var deleted = server.AddFolder("Deleted");
        server.AddFolder("Junk");
        inbox.Add(new FakeMail(1, "old"), new FakeMail(2, "other"));
        using var client = new ImapMailServer(server.Port, (_, _, _, _) => true);
        await client.SignInAsync("127.0.0.1", "ming@outlook.com", new TokenCredential(Token), CancellationToken.None);
        var settings = new MailSettings("ming@outlook.com", [], new Uri("https://outlook.live.com/mail/")) { Folders = Services.MailServices.Of("outlook").Folders };
        var poller = new MailPoller(client, settings, TimeProvider.System, _ => { });
        var first = await poller.PollAsync(null, CancellationToken.None);
        Assert.Empty(first.Items);

        inbox.Add(new FakeMail(3, "新的信", MessageId: "<m3@example.com>", SentAt: DateTimeOffset.UtcNow, ReceivedAt: DateTimeOffset.UtcNow));
        var second = await poller.PollAsync(first.Checkpoint, CancellationToken.None);
        var item = Assert.Single(second.Items);

        var state = Checkpoint.Parse(second.Checkpoint)!;
        var mover = new MailMover(client, saved => state = saved, _ => { }) { Folders = settings.Folders };
        state = await mover.ResumeAsync(MailMover.Want(state, [new TrashChange(item.Id, true)]), CancellationToken.None);
        Assert.Equal([1u, 2u], inbox.Mails.Select(m => m.Uid));
        Assert.Equal("新的信", Assert.Single(deleted.Mails).Subject);

        state = await mover.ResumeAsync(MailMover.Want(state, [new TrashChange(item.Id, false)]), CancellationToken.None);
        Assert.Empty(deleted.Mails);
        Assert.Equal(3, inbox.Mails.Count);
        Assert.Empty((await poller.PollAsync(state.Serialize(), CancellationToken.None)).Items);

        Assert.Equal(2, server.Commands.Count(c => c.StartsWith("UID MOVE", StringComparison.Ordinal)));
        Assert.DoesNotContain(server.Commands, c => c.Contains(@"\Deleted", StringComparison.Ordinal) || c.StartsWith("EXPUNGE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ContractChecks()
    {
        PluginContractChecks.CheckDescription(_bench.Plugin);
        await PluginContractChecks.CheckNeverLogsSecretsAsync(_bench.Plugin, _bench.Values, [Token]);
        _bench.Mailbox.OnConnect = s => s.Fail("SignIn", new AuthenticationException("AUTHENTICATE failed."));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(_bench.Plugin, _bench.Values, [Token]);
    }

    // 主程式執行中會換新的通行碼，斷線重連時要用新的
    [Fact]
    public async Task Reconnecting_UsesTheNewestToken()
    {
        var used = new List<string>();
        var token = "first";
        var values = new FieldValues(new Dictionary<string, string> { ["service"] = "outlook", ["account"] = "ming@outlook.com", ["skipFolders"] = "[]" }, _ => token);
        foreach (var next in new[] { "first", "second" })
        {
            token = next;
            using var server = new FakeImapServer { Token = next, LacksPasswordSignIn = true };
            server.AddFolder("INBOX");
            var plugin = new EmailPlugin(_ => LocalMailServer.Connect(server.Port), TimeProvider.System);
            await plugin.TestConnectionAsync(values, CancellationToken.None);
            used.Add(server.TokenMessage!);
        }

        Assert.Equal(["first", "second"], used.Select(m => m.Split("Bearer ")[1].TrimEnd('\u0001')));
    }
}
