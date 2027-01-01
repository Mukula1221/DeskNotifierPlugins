namespace DeskNotifier.Plugins.Email.Tests;

public class MailHostTests
{
    [Theory]
    [InlineData("imap.example.com", "imap.example.com", 993)]
    [InlineData("  imap.example.com ", "imap.example.com", 993)]
    [InlineData("imap.example.com:1993", "imap.example.com", 1993)]
    [InlineData("203.0.113.5", "203.0.113.5", 993)]
    [InlineData("nas", "nas", 993)]
    public void Parse_ReadsHostAndPort(string text, string host, int port) => Assert.Equal((host, port), MailHost.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://imap.example.com")]
    [InlineData("imap.example.com/mail")]
    [InlineData("imap example.com")]
    [InlineData("ming@example.com")]
    [InlineData("imap.example.com:")]
    [InlineData("imap.example.com:abc")]
    [InlineData("imap.example.com:0")]
    [InlineData("imap.example.com:70000")]
    [InlineData("imap.example.com:993:1")]
    [InlineData(":993")]
    public void Parse_RefusesAnythingElse(string text) => Assert.Null(MailHost.Parse(text));

    [Theory]
    [InlineData("outlook.office365.com", true)]
    [InlineData("IMAP-MAIL.outlook.com", true)]
    [InlineData("outlook.office365.com.", true)]
    [InlineData("imap.example.com", false)]
    public void IsOutlook_KnowsTheTwoHosts(string host, bool expected) => Assert.Equal(expected, MailHost.IsOutlook(host));
}
