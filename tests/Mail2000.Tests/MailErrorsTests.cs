using System.Net.Sockets;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.PluginSdk;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class MailErrorsTests
{
    [Fact]
    public void AuthenticationFailure_BecomesSignInError()
    {
        var error = new AuthenticationException("secret password for amy at mail.example.com");

        var result = Assert.IsType<PluginSignInException>(MailErrors.Translate(error, duringConnect: false));

        Assert.Equal("帳號或密碼錯誤", result.Message);
        Assert.Same(error, result.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CertificateProblem_BecomesUnreachableWithoutEnglishText(bool duringConnect)
    {
        var error = new SslHandshakeException("The remote certificate is invalid for mail.example.com", new TlsException("x"));

        var result = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error, duringConnect));

        Assert.Equal("信箱主機的憑證有問題：憑證無法驗證", result.Message);
        Assert.Same(error, result.InnerException);
    }

    [Fact]
    public void ProtocolErrorWhileConnecting_MeansTheHostIsNotAMailServer()
    {
        var error = new ImapProtocolException("bad greeting from mail.example.com");

        var result = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error, duringConnect: true));

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", result.Message);
    }

    public static TheoryData<Exception> ConnectionLosses() =>
    [
        new SocketException(),
        new IOException("mail.example.com closed"),
        new ImapProtocolException("connection lost"),
        new ServiceNotConnectedException("not connected"),
        new TimeoutException(),
        new TaskCanceledException("timed out", new TimeoutException()),
    ];

    [Theory]
    [MemberData(nameof(ConnectionLosses))]
    public void ConnectionLoss_BecomesUnreachable(Exception error)
    {
        var result = Assert.IsType<PluginUnreachableException>(MailErrors.Translate(error, duringConnect: false));

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", result.Message);
        Assert.Same(error, result.InnerException);
    }

    [Fact]
    public void Cancellation_IsPassedThrough()
    {
        Assert.Null(MailErrors.Translate(new OperationCanceledException(new CancellationToken(true)), false));
        Assert.Null(MailErrors.Translate(new TaskCanceledException(), false));
    }

    [Fact]
    public void UnknownErrors_AreNotTranslated()
    {
        Assert.Null(MailErrors.Translate(new InvalidOperationException("bug"), false));
        Assert.Null(MailErrors.Translate(new NullReferenceException(), true));
    }

    [Fact]
    public void Messages_NeverCarrySecretsOrHostNames()
    {
        Exception[] errors =
        [
            new AuthenticationException("amy secret"),
            new SslHandshakeException("mail.example.com", new TlsException("x")),
            new ImapProtocolException("mail.example.com"),
            new SocketException(),
            new TimeoutException("mail.example.com"),
        ];

        foreach (var error in errors)
        {
            var message = MailErrors.Translate(error, duringConnect: true)!.Message;
            Assert.DoesNotContain("password", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("amy", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("example.com", message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
