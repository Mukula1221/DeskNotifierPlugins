using System.Text;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.SignIn;
using DeskNotifier.PluginSdk;
using MailKit.Security;

namespace DeskNotifier.Plugins.Email.Tests;

/// <summary>用通行碼登入，主機不收密碼。</summary>
public sealed class TokenSignInTests : IDisposable
{
    private const string Token = "eyJ0b2tlbg";

    private readonly FakeImapServer _server = new() { Token = Token, LacksPasswordSignIn = true };
    private readonly ImapMailServer _client;

    public TokenSignInTests()
    {
        _server.AddFolder("INBOX");
        _client = new ImapMailServer(_server.Port, (_, _, _, _) => true);
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task SendsTheAccountAndTheToken_ThenReadsMail()
    {
        await _client.SignInAsync("127.0.0.1", "ming@example.com", new TokenCredential(Token), CancellationToken.None);

        Assert.Equal("user=ming@example.com\u0001auth=Bearer eyJ0b2tlbg\u0001\u0001", _server.TokenMessage);
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("LOGIN", StringComparison.Ordinal));
        Assert.Equal(1, _server.SignInAttempts);
        Assert.Single(await _client.ListFoldersAsync(CancellationToken.None));
    }

    // 一直試可能讓帳號被鎖住
    [Fact]
    public async Task RefusedToken_IsSentOnce()
    {
        var error = await Assert.ThrowsAsync<AuthenticationException>(
            () => _client.SignInAsync("127.0.0.1", "ming@example.com", new TokenCredential("expired"), CancellationToken.None));

        Assert.Equal(1, _server.SignInAttempts);
        Assert.IsType<PluginSignInException>(MailErrors.Translate(error));
        Assert.DoesNotContain("expired", error.ToString(), StringComparison.Ordinal);
    }

    // 主機有時候只是暫時打不開信箱，而且使用者打開 IMAP 之後要自己恢復，所以要一直重試
    [Fact]
    public async Task HostTakesTheToken_ButHasNoMailbox_KeepsTryingAndSaysWhatToCheck()
    {
        _server.HasNoMailbox = true;
        await _client.SignInAsync("127.0.0.1", "ming@example.com", new TokenCredential(Token), CancellationToken.None);
        var poller = new MailPoller(_client, new MailSettings("ming@example.com", [], new Uri("https://outlook.live.com/mail/")), TimeProvider.System, _ => { });

        var shown = await Assert.ThrowsAsync<PluginUnreachableException>(() => poller.PollAsync(null, CancellationToken.None));

        Assert.Equal("登入成功，但是主機打不開信箱，請確認登入的帳號和填的一樣，而且信箱打開了 IMAP", shown.Message);
    }

    // 這種主機收到密碼一定會拒絕，所以不能送出去
    [Fact]
    public async Task Password_IsNotSent_WhenTheHostDoesNotTakeIt()
    {
        var error = await Record.ExceptionAsync(() => _client.SignInAsync("127.0.0.1", "ming@example.com", new PasswordCredential("hunter2"), CancellationToken.None));

        Assert.IsType<PluginSignInException>(MailErrors.Translate(error!));
        Assert.DoesNotContain(_server.Commands, c => c.Contains("hunter2", StringComparison.Ordinal) || c.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("\0ming@example.com\0hunter2")), StringComparison.Ordinal));
    }

    // 有人把它寫進 log 也不會外洩
    [Fact]
    public void Login_NeverPrintsTheSecret()
    {
        Assert.DoesNotContain("hunter2", new MailLogin("imap.example.com", 993, "ming", new PasswordCredential("hunter2")).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, new MailLogin("imap.example.com", 993, "ming", new TokenCredential(Token)).ToString(), StringComparison.Ordinal);
    }
}
