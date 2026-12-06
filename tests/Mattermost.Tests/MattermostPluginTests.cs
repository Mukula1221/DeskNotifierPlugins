using System.Net;
using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.Mattermost.Tests;

public class MattermostPluginTests
{
    [Fact] public void Description_PassesContractChecks() => PluginContractChecks.CheckDescription(new MattermostPlugin());

    [Fact] public void Fields_AreTheAgreedKeysInOrder() =>
        Assert.Equal(["server", "account", "password", "threads", "channels"], new MattermostPlugin().Fields.Select(f => f.Key));

    [Fact] public void Account_IsIdentityAndWarnsAboutOnlineStatus()
    {
        var account = new MattermostPlugin().Fields.Single(f => f.Key == "account");
        Assert.True(account.IsIdentity);
        Assert.Equal("工具開著時，Mattermost 不會把你當成離線。手機推播設成只有離線時才推，就會收不到。", account.Help);
    }

    [Fact] public void Threads_IsOnByDefault() => Assert.Equal("true", new MattermostPlugin().Fields.Single(f => f.Key == "threads").Default);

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

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("channels", Values(), CancellationToken.None);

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

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("channels", Values(), CancellationToken.None);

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

        var choices = await new MattermostPlugin(() => handler).LoadChoicesAsync("channels", Values(), CancellationToken.None);

        Assert.Equal(["公告", "公告"], choices.Select(c => c.Label));
    }

    [Fact]
    public async Task LoadChoices_UnknownField_Throws()
    {
        var handler = Server();

        await Assert.ThrowsAsync<ArgumentException>(() => new MattermostPlugin(() => handler).LoadChoicesAsync("threads", Values(), CancellationToken.None));

        Assert.Empty(handler.Requests);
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
            await Record.ExceptionAsync(() => plugin.LoadChoicesAsync("channels", Values(), CancellationToken.None)),
        };

        Assert.All(failures, ex =>
        {
            Assert.NotNull(ex);
            Assert.DoesNotContain(Password, ex.ToString());
            Assert.DoesNotContain(Token, ex.ToString());
        });
    }
}
