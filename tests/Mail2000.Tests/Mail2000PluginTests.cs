using DeskKit.Forms;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class Mail2000PluginTests
{
    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new Mail2000Plugin().Fields;
        Assert.Equal(["server", "account", "password", "interval", "skipFolders", "syncRead"], fields.Select(f => f.Key));

        var server = fields[0];
        Assert.Equal("信箱網址", server.Label);
        Assert.Equal(FieldKind.Url, server.Kind);
        Assert.True(server.IsRequired);
        Assert.False(server.IsIdentity);
        Assert.Equal("填你平常打開 Mail2000 網頁的網址。", server.Help);

        var account = fields[1];
        Assert.Equal("帳號", account.Label);
        Assert.Equal(FieldKind.Text, account.Kind);
        Assert.True(account.IsRequired);
        Assert.True(account.IsIdentity);

        var password = fields[2];
        Assert.Equal("密碼", password.Label);
        Assert.Equal(FieldKind.Secret, password.Kind);
        Assert.True(password.IsRequired);
        Assert.False(password.IsIdentity);

        var interval = fields[3];
        Assert.Equal("多久查一次", interval.Label);
        Assert.Equal(FieldKind.Choice, interval.Kind);
        Assert.True(interval.IsRequired);
        Assert.Equal("1", interval.Default);
        Assert.Equal([("1", "每 1 分鐘"), ("5", "每 5 分鐘")], interval.Choices.Select(c => (c.Value, c.Label)));

        var skip = fields[4];
        Assert.Equal("不用跳通知的資料夾", skip.Label);
        Assert.Equal(FieldKind.MultiChoice, skip.Kind);
        Assert.True(skip.LoadsChoices);
        Assert.False(skip.IsRequired);

        // 預設關閉：同事升級之後，信箱不會突然開始被改
        var sync = fields[5];
        Assert.Equal("已讀狀態同步到 Mail2000", sync.Label);
        Assert.Equal(FieldKind.Toggle, sync.Kind);
        Assert.Empty(sync.Default);
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new Mail2000Plugin().Info;
        Assert.Equal("mail2000", info.Id);
        Assert.Equal("Mail2000", info.Name);
        Assert.Equal("收件夾和你自己建的資料夾有新信時跳通知。", info.Description);
        Assert.Equal(new Version(0, 16, 0), info.MinimumHostVersion);
    }

    // 版本只寫在 .csproj。忘了寫的話 .NET 給 1.0.0，所以要確認 .csproj 真的有寫，不能只比版本號
    [Fact]
    public void Info_VersionIsTheOneInTheProjectFile()
    {
        var version = new Mail2000Plugin().Info.Version;
        var written = ProjectVersion.Of("Mail2000");
        Assert.NotNull(written);
        Assert.Equal(written, version);
        Assert.Equal(-1, version.Revision);
    }

    [Fact] public void Description_PassesTheContractChecks() => PluginContractChecks.CheckDescription(new Mail2000Plugin());

    [Theory, InlineData("1", 1), InlineData("5", 5), InlineData("", 1), InlineData("30", 1)]
    public void Interval_IsOneOrFiveMinutes(string value, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), GetInterval(new FieldValues(new Dictionary<string, string> { ["interval"] = value }, _ => null)));

    // GetInterval 是 protected，用 reflection 呼叫，plugin 才能維持 sealed
    private static TimeSpan GetInterval(FieldValues values) =>
        (TimeSpan)typeof(Mail2000Plugin).GetMethod("GetInterval", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(new Mail2000Plugin(), [values])!;

    private const string Password = "pw-secret-456";
    private const string Unreachable = "請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);

    private static FieldValues Values() => new(
        new Dictionary<string, string>
        {
            ["server"] = "https://mail.example.com/webmail", ["account"] = "ming@example.com", ["interval"] = "1", ["skipFolders"] = "[]",
        },
        key => key == "password" ? Password : null);

    private static (FakeMailbox Mailbox, FakeTimeProvider Time, Mail2000Plugin Plugin) Create()
    {
        var mailbox = new FakeMailbox().AddFolder("INBOX", FolderRole.Inbox);
        var time = new FakeTimeProvider(Start);
        return (mailbox, time, new Mail2000Plugin(mailbox.Connect, time));
    }

    // 開始執行，等第一輪補漏完成
    private static async Task<(Task Running, CancellationTokenSource Stop)> StartAsync(Mail2000Plugin plugin, RecordingContext context)
    {
        var stop = new CancellationTokenSource();
        var running = Task.Run(() => plugin.RunAsync(context, stop.Token));
        await context.WaitForAsync(c => c.Contains("CatchUpFinished"));
        return (running, stop);
    }

    private static async Task StopAsync(Task running, CancellationTokenSource stop)
    {
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        stop.Dispose();
    }

    // 插件在等下一輪的時候才推時間才有用，所以一直推到 isEnough 成立
    private static async Task AdvanceUntilAsync(FakeTimeProvider time, Func<bool> isEnough)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!isEnough())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("等了 10 秒還沒有等到");
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(20);
        }
    }

    private static int Count(RecordingContext context, string name) => context.Calls.Count(c => c == name || c.StartsWith($"{name} "));

    private static FieldValues SyncValues() => new(
        new Dictionary<string, string>
        {
            ["server"] = "https://mail.example.com/webmail", ["account"] = "ming@example.com", ["interval"] = "1", ["skipFolders"] = "[]",
            ["syncRead"] = "true",
        },
        key => key == "password" ? Password : null);

    private static async Task WaitUntilAsync(Func<bool> isEnough)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!isEnough())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("等了 10 秒還沒有等到");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task SyncRead_On_ChangesTheSeenFlag_AndWatchesUnreadAgain()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(SyncValues());
        var (running, stop) = await StartAsync(plugin, context);
        var uid = mailbox.Deliver("INBOX", time.GetUtcNow().AddMinutes(1));
        await AdvanceUntilAsync(time, () => Count(context, "Publish") == 1);
        var id = Assert.Single(context.Items).Id;

        context.AddReadChange(new ReadChange("看不懂的編號", true));
        context.AddReadChange(new ReadChange(id, true));
        await WaitUntilAsync(() => mailbox.IsSeen("INBOX", uid));

        // 下一輪看到已讀記號，收回。工具那邊本來就是已讀
        await AdvanceUntilAsync(time, () => Count(context, "MarkRead") == 1);

        context.AddReadChange(new ReadChange(id, false));
        await WaitUntilAsync(() => !mailbox.IsSeen("INBOX", uid));

        // 放回「通知過、還沒讀」的清單，之後在網頁讀過，工具會再收到
        mailbox.SetFlags("INBOX", uid, isSeen: true);
        await AdvanceUntilAsync(time, () => Count(context, "MarkRead") == 2);
        await StopAsync(running, stop);

        Assert.Contains($"1 SetSeen INBOX 1 {uid} True", mailbox.Calls);
        Assert.Contains($"1 SetSeen INBOX 1 {uid} False", mailbox.Calls);
        Assert.DoesNotContain(context.Calls, c => c.Contains("沒有同步到來源", StringComparison.Ordinal));
        PluginContractChecks.CheckCalls(context);
    }

    [Fact]
    public async Task SyncRead_Off_LeavesTheMailboxAlone()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(Values());
        var (running, stop) = await StartAsync(plugin, context);
        var uid = mailbox.Deliver("INBOX", time.GetUtcNow().AddMinutes(1));
        await AdvanceUntilAsync(time, () => Count(context, "Publish") == 1);

        context.AddReadChange(new ReadChange(context.Items[0].Id, true));
        var polls = mailbox.Calls.Count(c => c.EndsWith(" ListFolders", StringComparison.Ordinal));
        await AdvanceUntilAsync(time, () => mailbox.Calls.Count(c => c.EndsWith(" ListFolders", StringComparison.Ordinal)) > polls);
        await StopAsync(running, stop);

        Assert.DoesNotContain(mailbox.Calls, c => c.Contains("SetSeen", StringComparison.Ordinal));
        Assert.False(mailbox.IsSeen("INBOX", uid));
    }

    [Fact]
    public async Task SyncRead_FolderRebuilt_OnlyLogs()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(SyncValues());
        var (running, stop) = await StartAsync(plugin, context);
        var uid = mailbox.Deliver("INBOX", time.GetUtcNow().AddMinutes(1));
        await AdvanceUntilAsync(time, () => Count(context, "Publish") == 1);

        mailbox.SetValidity("INBOX", 2);
        context.AddReadChange(new ReadChange(context.Items[0].Id, true));
        await context.WaitForAsync(c => c.Contains("Log INBOX：資料夾重建過或打不開，1 封信的已讀狀態沒有同步"));
        await StopAsync(running, stop);

        Assert.False(mailbox.IsSeen("INBOX", uid));
    }

    [Fact]
    public async Task TwoPolls_SignInOnce()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(Values());
        var (running, stop) = await StartAsync(plugin, context);

        mailbox.Deliver("INBOX", time.GetUtcNow().AddMinutes(1), subject: "第二輪才到");
        await AdvanceUntilAsync(time, () => Count(context, "Publish") == 1);
        await StopAsync(running, stop);

        Assert.Equal(1, mailbox.SignIns);
        Assert.Contains("1 SignIn mail.example.com", mailbox.Calls);
        Assert.Single(mailbox.Connections);
        Assert.True(mailbox.Connections[0].IsDisposed);
        Assert.Equal(["Log 登入信箱"], context.Calls.Where(c => c.StartsWith("Log")));
        Assert.Equal("第二輪才到\n內文", Assert.Single(context.Items).Body);
        PluginContractChecks.CheckCalls(context);
    }

    [Fact]
    public async Task DroppedConnection_AtTheFirstCommand_ReconnectsOnceInTheSamePoll()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(Values());
        var (running, stop) = await StartAsync(plugin, context);

        // 兩輪之間主機切斷閒置的連線
        mailbox.Connections[0].Fail("ListFolders", new IOException("connection reset by mail.example.com"));
        mailbox.Deliver("INBOX", time.GetUtcNow().AddMinutes(1));
        await AdvanceUntilAsync(time, () => Count(context, "Publish") == 1);

        Assert.False(running.IsCompleted);
        Assert.Equal(2, mailbox.SignIns);
        var calls = mailbox.Calls.ToList();
        Assert.True(calls.IndexOf("1 Dispose") < calls.IndexOf("2 SignIn mail.example.com"), string.Join("、", calls));
        Assert.Single(context.Calls, c => c == "ReportConnected");
        Assert.Contains("Log 沿用的連線斷了，重新連線", context.Calls);
        await StopAsync(running, stop);
        Assert.All(mailbox.Connections, c => Assert.True(c.IsDisposed));
    }

    [Fact]
    public async Task DroppedConnection_AndReconnectFails_IsUnreachable()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(Values());
        var (running, stop) = await StartAsync(plugin, context);

        mailbox.OnConnect = server => server.Fail("ListFolders", new IOException("still down"));
        mailbox.Connections[0].Fail("ListFolders", new IOException("connection reset"));
        await AdvanceUntilAsync(time, () => running.IsCompleted);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => running);
        Assert.Equal(Unreachable, error.Message);
        Assert.Equal(2, mailbox.SignIns);
        Assert.Equal(2, mailbox.Connections.Count);
        Assert.All(mailbox.Connections, c => Assert.True(c.IsDisposed));
        stop.Dispose();
    }

    [Fact]
    public async Task DroppedConnection_AfterTheFirstCommand_IsUnreachableWithoutReconnecting()
    {
        var (mailbox, time, plugin) = Create();
        var context = new RecordingContext(Values());
        var (running, stop) = await StartAsync(plugin, context);

        mailbox.Connections[0].Fail("GetPosition", new IOException("connection reset"));
        await AdvanceUntilAsync(time, () => running.IsCompleted);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => running);
        Assert.Equal(Unreachable, error.Message);
        Assert.Equal(1, mailbox.SignIns);
        stop.Dispose();
    }

    [Fact]
    public async Task WrongPassword_IsSignIn_AndSignsInOnce()
    {
        var (mailbox, _, plugin) = Create();
        mailbox.OnConnect = server => server.Fail("SignIn", new MailKit.Security.AuthenticationException("bad password for ming"));

        var run = await Assert.ThrowsAsync<PluginSignInException>(() => plugin.RunAsync(new RecordingContext(Values()), CancellationToken.None));

        Assert.Equal("帳號或密碼錯誤", run.Message);
        Assert.Equal(1, mailbox.SignIns);
        Assert.True(mailbox.Connections[0].IsDisposed);

        var test = await Assert.ThrowsAsync<PluginSignInException>(() => plugin.TestConnectionAsync(Values(), CancellationToken.None));
        Assert.Equal("帳號或密碼錯誤", test.Message);
        Assert.Equal(2, mailbox.SignIns);
    }

    [Fact]
    public async Task LoadChoices_ListsFoldersAsATree()
    {
        var (mailbox, _, plugin) = Create();
        mailbox.AddFolder("專案").AddFolder("專案/客戶A").AddFolder("Trash", FolderRole.Trash).AddFolder("電子報");

        var choices = await plugin.LoadChoicesAsync("skipFolders", Values(), CancellationToken.None);

        Assert.Equal(
            [("專案", "專案", null), ("專案/客戶A", "客戶A", "專案"), ("電子報", "電子報", (string?)null)],
            choices.Select(c => (c.Value, c.Label, c.Parent)));
        Assert.Equal(["1 SignIn mail.example.com", "1 ListFolders", "1 SignOut", "1 Dispose"], mailbox.Calls);
    }

    [Fact]
    public async Task LoadChoices_ForAnotherField_Throws()
    {
        var (mailbox, _, plugin) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => plugin.LoadChoicesAsync("interval", Values(), CancellationToken.None));

        Assert.Empty(mailbox.Connections);
    }

    private const string HiddenSubject = "機密主旨-不能出現-123";
    private const string HiddenName = "寄件人名稱-不能出現-456";
    private const string HiddenAddress = "sender-hidden-789@example.com";

    [Fact]
    public async Task ContractChecks()
    {
        var (mailbox, time, plugin) = Create();
        mailbox.AddFolder("專案");
        var first = new RecordingContext(Values());
        await StopAsync(await StartAsync(plugin, first));
        mailbox.Deliver("專案", time.GetUtcNow(), subject: "關機時到的");
        var second = new RecordingContext(Values(), first.Checkpoint);
        await StopAsync(await StartAsync(plugin, second));

        Assert.Equal("關機時到的\n內文", Assert.Single(second.Items).Body);
        Assert.True(second.Items[0].IsCatchUp);
        PluginContractChecks.CheckCalls(first);
        PluginContractChecks.CheckCalls(second);

        await PluginContractChecks.CheckStopsQuicklyAsync(Create().Plugin, Values(), TimeSpan.FromSeconds(10));
        var (hanging, _, hangingPlugin) = Create();
        hanging.Hangs = true;
        await PluginContractChecks.CheckStopsQuicklyAsync(hangingPlugin, Values(), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

        // 每次列資料夾都多一封會跳的信，和一封主旨、寄件人都是秘密的搬來的舊信：舊信會讀到，但是不能跑進 log 和 checkpoint
        var (secrets, secretsTime, secretsPlugin) = Create();
        secrets.BeforeList = () =>
        {
            secrets.Deliver("INBOX", secretsTime.GetUtcNow(), subject: "可以出現的主旨", fromName: "王小明");
            secrets.Deliver("INBOX", secretsTime.GetUtcNow().AddDays(-7), HiddenSubject, HiddenName, HiddenAddress);
        };
        await PluginContractChecks.CheckNeverLogsSecretsAsync(secretsPlugin, Values(), [Password, HiddenSubject, HiddenName, HiddenAddress]);
        Assert.Contains(secrets.Calls, c => c.Contains("FetchNew"));
    }

    private static Task StopAsync((Task Running, CancellationTokenSource Stop) started) => StopAsync(started.Running, started.Stop);
}
