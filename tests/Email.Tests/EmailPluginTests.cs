using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using MailKit.Security;

namespace DeskNotifier.Plugins.Email.Tests;

public class EmailPluginTests
{
    private readonly Bench _bench = new();

    private static List<SettingField> FieldsShownFor(string service) =>
        [.. new EmailPlugin().Fields.Where(f => f.IsVisible(new Dictionary<string, string> { ["service"] = service }))];

    [Theory]
    [InlineData("gmail", "信箱服務|帳號|應用程式密碼|多久查一次|不用跳通知的分頁|不用跳通知的資料夾|垃圾郵件也要通知|已讀狀態同步到信箱|刪除通知時把信移到垃圾桶")]
    [InlineData("icloud", "信箱服務|帳號|App 專用密碼|多久查一次|不用跳通知的資料夾|垃圾郵件也要通知|已讀狀態同步到信箱|刪除通知時把信移到垃圾桶")]
    [InlineData("yahoo", "信箱服務|帳號|應用程式密碼|多久查一次|不用跳通知的資料夾|垃圾郵件也要通知|已讀狀態同步到信箱|刪除通知時把信移到垃圾桶")]
    [InlineData("outlook", "信箱服務|程式編號|帳號|Microsoft 帳號|多久查一次|不用跳通知的資料夾|垃圾郵件也要通知|已讀狀態同步到信箱|刪除通知時把信移到垃圾桶")]
    [InlineData("other", "信箱服務|收信主機|網頁版網址|帳號|密碼|多久查一次|不用跳通知的資料夾|垃圾郵件也要通知|已讀狀態同步到信箱|刪除通知時把信移到垃圾桶")]
    public void Fields_ShowWhatEachServiceNeeds(string service, string labels) => Assert.Equal(labels.Split('|'), FieldsShownFor(service).Select(f => f.Label));

    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new EmailPlugin().Fields.ToDictionary(f => f.Key);

        Assert.Equal("gmail", fields["service"].Default);
        Assert.Equal([("gmail", "Gmail"), ("icloud", "iCloud"), ("yahoo", "Yahoo"), ("outlook", "Outlook"), ("other", "其他")], fields["service"].Choices.Select(c => (c.Value, c.Label)));
        Assert.True(fields["account"] is { IsRequired: true, IsIdentity: true, Kind: FieldKind.Text });
        Assert.All(fields.Values.Where(f => f.Kind == FieldKind.Secret), f => Assert.True(f.IsRequired));
        Assert.Equal(5, fields.Values.Count(f => f.Kind == FieldKind.Secret));

        // 不是身分的話，匯入別人改過主機的設定檔，舊密碼會送到他的主機
        Assert.True(fields["host"] is { IsRequired: true, IsIdentity: true, Kind: FieldKind.Text });
        Assert.True(fields["web"] is { IsRequired: false, Kind: FieldKind.Url });

        var tabs = fields["skipTabs"];
        Assert.Equal([("promotions", "促銷內容"), ("social", "社群網路"), ("forums", "論壇"), ("updates", "最新快訊")], tabs.Choices.Select(c => (c.Value, c.Label)));
        Assert.Equal("""["promotions","social","forums"]""", tabs.Default);
        Assert.False(tabs.IsRequired);

        // 會改信箱和會多跳的都預設關閉
        Assert.All(fields.Values.Where(f => f.Kind == FieldKind.Toggle), f => Assert.Empty(f.Default));
        Assert.Equal("主旨前面會加「[垃圾郵件]」。", fields["junk"].Help);
        Assert.Equal("移回收件夾時，信也會移回原本的資料夾。", fields["syncTrash"].Help);

        // Yahoo 的說明頁：有些帳號沒有這個選項，客服也不能開。不寫的話使用者會一直找
        Assert.Equal("在 Yahoo 的「帳號安全性」頁面產生。有些帳號沒有這個選項，不能用。", fields["yahooPassword"].Help);
        Assert.DoesNotContain(fields.Values, f => (f.Label + f.Help).Contains("Windows", StringComparison.Ordinal));
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new EmailPlugin().Info;
        Assert.Equal(("email", "電子郵件", "#0F766E"), (info.Id, info.Name, info.AccentColor));
        Assert.Equal("Gmail、Outlook、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信時跳通知。", info.Description);
        Assert.Equal(new Version(1, 11, 0), info.MinimumHostVersion);
    }

    // 版本只寫在 .csproj。忘了寫的話 .NET 給 1.0.0，所以要確認 .csproj 真的有寫，不能只比版本號
    [Fact]
    public void Info_VersionIsTheOneInTheProjectFile()
    {
        var written = ProjectVersion.Of("Email");
        Assert.NotNull(written);
        Assert.Equal(written, new EmailPlugin().Info.Version);
    }

    [Fact] public void Description_PassesTheContractChecks() => PluginContractChecks.CheckDescription(new EmailPlugin());

    [Theory]
    [InlineData("gmail", "ming@example.com", "imap.gmail.com", "ming@example.com", "abcdefghijklmnop")]
    [InlineData("icloud", "ming@icloud.com", "imap.mail.me.com", "ming", "abcdefghijklmnop")]
    [InlineData("icloud", " ming@ME.com ", "imap.mail.me.com", "ming", "abcdefghijklmnop")]
    [InlineData("icloud", "ming@example.com", "imap.mail.me.com", "ming@example.com", "abcdefghijklmnop")]
    [InlineData("yahoo", "ming@yahoo.com", "imap.mail.yahoo.com", "ming@yahoo.com", "abcdefghijklmnop")]
    [InlineData("other", "ming", "imap.example.com", "ming", "abcd efgh ijkl mnop")]
    public async Task SignsIn_ToTheRightHost_WithTheRightName(string service, string account, string host, string name, string password)
    {
        _bench.Set("service", service).Set("account", account).Set("host", "imap.example.com:1993");

        await _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None);

        var server = Assert.Single(_bench.Mailbox.Connections);
        Assert.Equal((host, name, password), server.SignedInWith);
        Assert.Equal([service == "other" ? 1993 : 993], _bench.Ports);
    }

    // 每家各有一個密碼欄位，換服務時不會把 Gmail 的密碼送到別家
    [Theory, InlineData("icloud"), InlineData("yahoo"), InlineData("outlook"), InlineData("other")]
    public async Task SwitchingService_DoesNotSendTheOldPassword(string service)
    {
        _bench.Secrets = new() { ["gmailPassword"] = "gmail-secret" };
        _bench.Set("service", service).Set("host", "imap.example.com");

        await _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None);

        Assert.Equal("", Assert.Single(_bench.Mailbox.Connections).SignedInWith?.Password);
    }

    [Theory]
    [InlineData("https://imap.example.com", "請填收信主機，例如 imap.example.com")]
    [InlineData("imap.example.com:abc", "請填收信主機，例如 imap.example.com")]
    [InlineData("outlook.office365.com", "請在「信箱服務」選 Outlook")]
    public async Task BadHost_IsRefused_BeforeConnecting(string host, string reason)
    {
        _bench.Set("service", "other").Set("host", host);

        foreach (var attempt in new Func<Task>[]
        {
            () => _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None),
            () => _bench.Plugin.LoadChoicesAsync("skipFolders", _bench.Values, CancellationToken.None),
        })
            Assert.Equal(reason, (await Assert.ThrowsAsync<PluginSignInException>(attempt)).Message);

        Assert.Empty(_bench.Mailbox.Connections);
    }

    [Theory]
    [InlineData("gmail", "帳號或密碼錯誤，請確認填的是應用程式密碼")]
    [InlineData("yahoo", "帳號或密碼錯誤，請確認填的是應用程式密碼")]
    [InlineData("icloud", "帳號或密碼錯誤，請確認填的是 App 專用密碼")]
    [InlineData("other", "帳號或密碼錯誤")]
    public async Task WrongPassword_RemindsWhichPasswordToUse(string service, string reason)
    {
        _bench.Set("service", service).Set("host", "imap.example.com").Mailbox.OnConnect = s => s.Fail("SignIn", new AuthenticationException("refused"));

        Assert.Equal(reason, (await Assert.ThrowsAsync<PluginSignInException>(() => _bench.Plugin.TestConnectionAsync(_bench.Values, CancellationToken.None))).Message);
        Assert.Equal(1, _bench.Mailbox.SignIns);
    }

    [Theory]
    [InlineData("gmail", "ming@example.com", 0x18f0abcdef123456UL, "https://mail.google.com/mail/?authuser=ming%40example.com#all/18f0abcdef123456")]
    [InlineData("gmail", "ming", 0x18f0abcdef123456UL, "https://mail.google.com/mail/?authuser=ming%40gmail.com#all/18f0abcdef123456")]
    [InlineData("gmail", "ming@example.com", null, "https://mail.google.com/mail/?authuser=ming%40example.com")]
    [InlineData("icloud", "ming@icloud.com", null, "https://www.icloud.com/mail")]
    [InlineData("yahoo", "ming@yahoo.com", null, "https://mail.yahoo.com/")]
    [InlineData("other", "ming", null, "https://webmail.example.com/")]
    public async Task OpenUri_OpensTheMail_OrTheWebsite(string service, string account, ulong? id, string expected)
    {
        _bench.Set("service", service).Set("account", account).Set("host", "imap.example.com").Set("web", "https://webmail.example.com");
        var checkpoint = (await _bench.RunAsync()).Checkpoint;
        _bench.Mailbox.Deliver("INBOX", _bench.Now, gmailId: id);

        var item = Assert.Single((await _bench.RunAsync(checkpoint: checkpoint)).Items);

        Assert.Equal(expected, item.OpenUri.AbsoluteUri);
    }

    // 不是 https 的網址主程式不會打開，通知上就沒有「打開網頁」
    [Fact]
    public async Task WithoutAWebsite_StillNotifies()
    {
        _bench.Set("service", "other").Set("host", "imap.example.com");
        var checkpoint = (await _bench.RunAsync()).Checkpoint;
        _bench.Mailbox.Deliver("INBOX", _bench.Now);

        Assert.NotEqual(Uri.UriSchemeHttps, Assert.Single((await _bench.RunAsync(checkpoint: checkpoint)).Items).OpenUri.Scheme);
    }

    [Fact]
    public async Task LoadChoices_ListsTheLabels_WithoutGmailsOwn()
    {
        _bench.Gmail().AddFolders(("專案", FolderRole.Normal, true), ("專案/客戶A", FolderRole.Normal, true));

        var choices = await _bench.Plugin.LoadChoicesAsync("skipFolders", _bench.Values, CancellationToken.None);

        Assert.Equal([("專案", null), ("專案/客戶A", "專案")], choices.Select(c => (c.Value, c.Parent)));
    }

    [Fact]
    public async Task ContractChecks()
    {
        var bench = new Bench().Gmail().Set("junk", "true").Set("syncRead", "true").Set("syncTrash", "true").Set("skipTabs", """["promotions"]""");
        bench.Mailbox.BeforeList = () =>
        {
            bench.Mailbox.Deliver("INBOX", bench.Now, gmailId: 0x18f0abcdef123456);
            bench.Mailbox.Deliver("[Gmail]/垃圾郵件", bench.Now);
        };
        var values = bench.Values;

        await PluginContractChecks.CheckStopsQuicklyAsync(bench.Plugin, values, TimeSpan.FromSeconds(5));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(bench.Plugin, values, [Bench.Password, "abcdefghijklmnop"]);

        var checkpoint = (await bench.RunAsync()).Checkpoint;
        var context = await bench.RunAsync(checkpoint: checkpoint);
        Assert.NotEmpty(context.Items);
        PluginContractChecks.CheckCalls(context);
        Assert.DoesNotContain(context.Calls, call => call.StartsWith("Log ", StringComparison.Ordinal) && (call.Contains("18f0abcdef123456", StringComparison.OrdinalIgnoreCase) || call.Contains("ming", StringComparison.Ordinal)));

        var hanging = new Bench();
        hanging.Mailbox.Hangs = true;
        await PluginContractChecks.CheckStopsQuicklyAsync(hanging.Plugin, hanging.Values, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));

        var refusing = new Bench();
        refusing.Mailbox.OnConnect = s => s.Fail("SignIn", new AuthenticationException("refused"));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(refusing.Plugin, refusing.Values, [Bench.Password, "abcdefghijklmnop"]);
    }

    // 安裝之前看到的範例，要和真的通知一樣
    [Fact]
    public async Task Preview_LooksLikeTheRealNotifications()
    {
        var checkpoint = (await _bench.RunAsync()).Checkpoint;
        var first = _bench.Mailbox.Deliver("INBOX", _bench.Now, "週五會議改到下午三點", "王小明", "wang@example.com");
        _bench.Mailbox.SetBody("INBOX", first, "會議室也換到五樓");
        var second = _bench.Mailbox.Deliver("INBOX", _bench.Now, "報價單", "陳小華", "chen@example.com");
        _bench.Mailbox.SetBody("INBOX", second, null, attachments: [new MailAttachment("報價單.pdf", 10), new MailAttachment("a.png", 10), new MailAttachment("b.png", 10)]);

        var items = (await _bench.RunAsync(checkpoint: checkpoint)).Items;

        Assert.Equal(PreviewSamples.Of("Email"), items.Select(PreviewSamples.LineOf));
    }
}
