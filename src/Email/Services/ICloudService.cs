namespace DeskNotifier.Plugins.Email.Services;

internal sealed class ICloudService() : AppPasswordService("icloud", "iCloud")
{
    private static readonly string[] AppleDomains = ["icloud.com", "me.com", "mac.com"];

    protected override string Host => "imap.mail.me.com";

    protected override Uri Web { get; } = new("https://www.icloud.com/mail");

    protected override string PasswordLabel => "App 專用密碼";

    protected override string PasswordHelp => "在 Apple 帳號的「App 專用密碼」產生，要先開雙重認證。";

    // Apple 自己的網域只送 @ 前面，用自己網域的照原樣送
    protected override string SignInName(string account) =>
        account.Split('@') is [var name, var domain] && AppleDomains.Contains(domain, StringComparer.OrdinalIgnoreCase) ? name : account;
}
