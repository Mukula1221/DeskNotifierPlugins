using System.Net;
using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Mattermost.Tests;

public class MattermostPluginTests
{
    // 登入時 Mattermost 會給 cookie。留著的話，檔案轉到同網域的另一台主機時會跟著送過去
    [Fact]
    public void Connection_DoesNotFollowRedirects_OrKeepCookies()
    {
        using var handler = MattermostPlugin.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact] public void Description_PassesContractChecks() => PluginContractChecks.CheckDescription(new MattermostPlugin());

    [Fact] public void Fields_AreTheAgreedKeysInOrder() =>
        Assert.Equal(["server", "account", "password", "notify", "threads", "quietChannels", "syncRead"], new MattermostPlugin().Fields.Select(f => f.Key));

    // 預設關閉：同事升級之後，Mattermost 不會突然開始被改
    [Fact] public void SyncRead_IsOffByDefault_AndSaysEarlierMessagesFollow()
    {
        var sync = new MattermostPlugin().Fields.Single(f => f.Key == "syncRead");
        Assert.Equal("已讀狀態同步到 Mattermost", sync.Label);
        Assert.Equal(FieldKind.Toggle, sync.Kind);
        Assert.Empty(sync.Default);
        Assert.Equal("在這裡標成已讀或未讀，Mattermost 上也跟著改。同一個頻道裡更早的訊息會一起變成已讀。", sync.Help);
    }

    [Fact] public void Account_IsIdentityAndWarnsAboutOnlineStatus()
    {
        var account = new MattermostPlugin().Fields.Single(f => f.Key == "account");
        Assert.True(account.IsIdentity);
        Assert.Equal("工具開著時，Mattermost 不會把你當成離線。手機推播設成只有離線時才推，就會收不到。", account.Help);
    }

    // 已讀同步要主程式 0.16.0
    [Fact] public void Info_NeedsHost190() => Assert.Equal(new Version(1, 9, 0), new MattermostPlugin().Info.MinimumHostVersion);

    // 版本只寫在 .csproj。忘了寫的話 .NET 給 1.0.0，所以要確認 .csproj 真的有寫，不能只比版本號
    [Fact] public void Info_VersionIsTheOneInTheProjectFile()
    {
        var version = new MattermostPlugin().Info.Version;
        var written = ProjectVersion.Of("Mattermost");
        Assert.NotNull(written);
        Assert.Equal(written, version);
        Assert.Equal(-1, version.Revision);
    }

    [Fact] public void Notify_IsAChoiceLikeTheWebApp()
    {
        var field = new MattermostPlugin().Fields.Single(f => f.Key == "notify");
        Assert.Equal("通知內容", field.Label);
        Assert.Equal(FieldKind.Choice, field.Kind);
        Assert.Equal("all", field.Default);
        Assert.False(field.IsRequired);
        Assert.Equal(
            [new FieldChoice("all", "所有的新訊息"), new FieldChoice("mention", "提及、私人訊息與群組訊息"), new FieldChoice("none", "無")],
            field.Choices);
    }

    [Fact] public void QuietChannels_OnlyShownWhenNotifyingAllMessages() =>
        Assert.Equal(new FieldCondition("notify", "all"), new MattermostPlugin().Fields.Single(f => f.Key == "quietChannels").VisibleWhen);

    [Fact] public void Threads_IsOnByDefault() => Assert.Equal("true", new MattermostPlugin().Fields.Single(f => f.Key == "threads").Default);

    [Fact] public void QuietChannels_IsOptionalMultiChoiceLoadedFromServer()
    {
        var field = new MattermostPlugin().Fields.Single(f => f.Key == "quietChannels");
        Assert.Equal("這些頻道不用每則都通知", field.Label);
        Assert.Equal(FieldKind.MultiChoice, field.Kind);
        Assert.True(field.LoadsChoices);
        Assert.False(field.IsRequired);
        Assert.Null(field.Help);
    }

    // 設計文件第 10 節：插件只能參考 PluginSdk
    [Fact] public void Plugin_ReferencesOnlyTheSdkAndDotNet()
    {
        var names = typeof(MattermostPlugin).Assembly.GetReferencedAssemblies().Select(a => a.Name!);
        Assert.All(names, n => Assert.True(
            n is "DeskNotifier.PluginSdk" or "DeskKit.Forms" || n.StartsWith("System") || n is "netstandard" or "mscorlib", n));
    }

    private const string Password = "pw-secret-456";
    private const string Token = "tok-secret-123";

    private static FieldValues Values(string server = "https://chat.example.com") =>
        new(new Dictionary<string, string> { ["server"] = server, ["account"] = "ming" }, key => key == "password" ? Password : null);

    private static FakeHttpHandler Server() => new FakeHttpHandler().WithMattermost(Token);

    [Fact]
    public async Task TestConnection_SignsInReadsMeAndSignsOut()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me", """{"id":"u1","username":"ming"}""");

        await new MattermostPlugin(() => handler).TestConnectionAsync(Values(), CancellationToken.None);

        Assert.Equal(
            ["GET /api/v4/system/ping", "POST /api/v4/users/login", "GET /api/v4/users/me", "POST /api/v4/users/logout"],
            handler.Requests.Select(r => $"{r.Method} {r.Path}"));
    }

    [Fact]
    public async Task TestConnection_WrongPassword_ThrowsSignInAndSendsNoLogout()
    {
        var handler = Server();
        handler.On("POST", "/api/v4/users/login", """{"id":"api.user.login.invalid_credentials_email_username"}""", HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => new MattermostPlugin(() => handler).TestConnectionAsync(Values(), CancellationToken.None));

        Assert.Equal("帳號或密碼錯誤", ex.Message);
        Assert.DoesNotContain(handler.Requests, r => r.Path.EndsWith("/logout"));
    }

    [Fact]
    public async Task TestConnection_MeFails_StillSignsOutAndKeepsTheOriginalError()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.ServiceUnavailable);
        handler.On("POST", "/api/v4/users/logout", "{}", HttpStatusCode.ServiceUnavailable);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => new MattermostPlugin(() => handler).TestConnectionAsync(Values(), CancellationToken.None));

        Assert.Equal("主機暫時無法使用（HTTP 503）", ex.Message);
        Assert.Contains(handler.Requests, r => r.Path.EndsWith("/logout"));
    }

    [Fact]
    public async Task LoadChoices_OnlyPublicAndPrivateChannels_SortedByName()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me/channels", """
            [{"id":"c1","team_id":"t1","type":"O","display_name":"beta"},
             {"id":"d1","team_id":"","type":"D","display_name":""},
             {"id":"c2","team_id":"t1","type":"P","display_name":"Alpha"},
             {"id":"g1","team_id":"","type":"G","display_name":"a, b, c"},
             {"id":"c3","team_id":"t1","type":"O","display_name":"charlie"}]
            """);

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("quietChannels", Values(), CancellationToken.None);

        Assert.Equal([new FieldChoice("c2", "Alpha"), new FieldChoice("c1", "beta"), new FieldChoice("c3", "charlie")], choices);
        Assert.Equal("POST /api/v4/users/logout", $"{handler.Requests.Last().Method} {handler.Requests.Last().Path}");
    }

    [Fact]
    public async Task LoadChoices_DuplicateNameAcrossTeams_AddsTeamName()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me/channels", """
            [{"id":"c1","team_id":"t1","type":"O","display_name":"測試環境"},
             {"id":"c2","team_id":"t2","type":"O","display_name":"測試環境"},
             {"id":"c3","team_id":"t1","type":"O","display_name":"公告"}]
            """);
        handler.On("GET", "/api/v4/users/me/teams", """[{"id":"t1","name":"team-a","display_name":"團隊甲"},{"id":"t2","name":"team-b","display_name":"團隊乙"}]""");

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("quietChannels", Values(), CancellationToken.None);

        Assert.Equivalent(new[] { "公告", "測試環境（團隊甲）", "測試環境（團隊乙）" }, choices.Select(c => c.Label).ToArray());
        Assert.Equal("c1", choices.Single(c => c.Label == "測試環境（團隊甲）").Value);
        Assert.Equal("c2", choices.Single(c => c.Label == "測試環境（團隊乙）").Value);
    }

    [Fact]
    public async Task LoadChoices_SameNameInOneTeamOnly_KeepsPlainLabel()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me/channels", """
            [{"id":"c1","team_id":"t1","type":"O","display_name":"公告"},{"id":"c2","team_id":"t1","type":"P","display_name":"公告"}]
            """);

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("quietChannels", Values(), CancellationToken.None);

        Assert.Equal(["公告", "公告"], choices.Select(c => c.Label));
    }

    [Fact]
    public async Task LoadChoices_UnknownField_Throws()
    {
        var handler = Server();

        await Assert.ThrowsAsync<ArgumentException>(() => new MattermostPlugin(() => handler).LoadChoicesAsync("threads", Values(), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => new MattermostPlugin(() => handler).LoadChoicesAsync("channels", Values(), CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    // 執行用的假主機：一個私訊頻道，第一次執行之後才有一則會跳的私訊和一則自己發的訊息，第二次執行才補得到
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
    private const string HiddenText = "不能出現的訊息內容-789";

    private static FakeHttpHandler RunningServer()
    {
        var at = Now.ToUnixTimeMilliseconds() + 1000;
        var handler = Server();
        handler.On("GET", "/api/v4/config/client", """{"CollapsedThreads":"always_on"}""");
        handler.On("GET", "/api/v4/users/me/channel_members", """[{"channel_id":"d1","last_viewed_at":0,"notify_props":{}}]""");
        // 每次執行補漏前都先讀一次 config/client。只讀過一次就是第一次執行，那時兩則訊息還沒發
        handler.On("GET", "/api/v4/users/me/channels", _ =>
        {
            var lastPostAt = handler.Requests.Count(r => r.Path == "/api/v4/config/client") <= 1 ? at - 1000 : at + 1;
            return FakeHttpHandler.Reply($$"""[{"id":"d1","team_id":"","type":"D","display_name":"","last_post_at":{{lastPostAt}}}]""");
        });
        handler.On("GET", "/api/v4/users/me/teams", """[{"id":"t1","name":"team-a"}]""");
        handler.On("GET", "/api/v4/users/u2", """{"id":"u2","username":"hua"}""");
        handler.On("GET", "/api/v4/channels/d1/posts", $$$"""
            {"order":["p2","p1"],"posts":{
              "p1":{"id":"p1","channel_id":"d1","root_id":"","user_id":"u2","message":"在嗎","type":"","create_at":{{{at}}}},
              "p2":{"id":"p2","channel_id":"d1","root_id":"","user_id":"u1","message":"{{{HiddenText}}}","type":"","create_at":{{{at + 1}}} } } }
            """);
        return handler;
    }

    private static MattermostPlugin RunningPlugin(FakeHttpHandler handler) =>
        new(() => handler, new FakeEventStream(), new FakeTimeProvider(Now));

    [Fact]
    public async Task Plugin_StopsWithinTenSeconds() =>
        await PluginContractChecks.CheckStopsQuicklyAsync(RunningPlugin(RunningServer()), Values(), TimeSpan.FromSeconds(10));

    [Fact]
    public async Task Plugin_NeverLogsSecrets() =>
        await PluginContractChecks.CheckNeverLogsSecretsAsync(RunningPlugin(RunningServer()), Values(), [Password, Token, HiddenText]);

    [Fact]
    public async Task Plugin_SecondRun_CatchesUpWhatWasMissed()
    {
        var handler = RunningServer();
        var plugin = RunningPlugin(handler);

        var first = new RecordingContext(Values());
        await RunUntilCaughtUpAsync(plugin, first);
        var second = new RecordingContext(Values(), first.Checkpoint);
        await RunUntilCaughtUpAsync(plugin, second);

        // 每次停止都登出，所以第二次又登入一次；沒有停止就斷線的情況由 MattermostRunnerTests 測
        Assert.Equal(2, handler.Requests.Count(r => r.Path == "/api/v4/users/login"));
        Assert.Equal(["p1"], second.Items.Select(i => i.Id));
        PluginContractChecks.CheckCalls(second);
    }

    private static async Task RunUntilCaughtUpAsync(MattermostPlugin plugin, RecordingContext context)
    {
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => plugin.RunAsync(context, stop.Token));
        await context.WaitForAsync(c => c.Contains("CatchUpFinished"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task Errors_NeverContainPasswordOrToken()
    {
        var handler = Server();
        handler.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.ServiceUnavailable);
        handler.On("GET", "/api/v4/users/me/channels", "{}", HttpStatusCode.Unauthorized);
        var plugin = new MattermostPlugin(() => handler);

        var failures = new[]
        {
            await Record.ExceptionAsync(() => plugin.TestConnectionAsync(Values(), CancellationToken.None)),
            await Record.ExceptionAsync(() => plugin.LoadChoicesAsync("quietChannels", Values(), CancellationToken.None)),
        };

        Assert.All(failures, ex =>
        {
            Assert.NotNull(ex);
            Assert.DoesNotContain(Password, ex.ToString());
            Assert.DoesNotContain(Token, ex.ToString());
        });
    }
}
