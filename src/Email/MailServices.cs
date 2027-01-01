using DeskNotifier.Plugins.Mail.Rules;

namespace DeskNotifier.Plugins.Email;

/// <summary>一家信箱服務，和別家不一樣的地方。</summary>
/// <param name="Key">存進設定的值，發布後不能改。</param>
internal sealed record MailService(string Key, string Label)
{
    /// <summary>收信主機。null 代表使用者自己填。</summary>
    public string? Host { get; init; }

    /// <summary>信箱的網頁。null 代表使用者自己填。</summary>
    public Uri? Web { get; init; }

    public string PasswordLabel { get; init; } = "密碼";

    public string? PasswordHelp { get; init; }

    /// <summary>密碼是網站產生的，不是使用者自己取的。複製下來中間會有空白。</summary>
    public bool IsGeneratedPassword => Host is not null;

    /// <summary>帳號是這些網域時，登入只送 @ 前面。</summary>
    public IReadOnlyList<string> BareNameDomains { get; init; } = [];

    public FolderRules Folders { get; init; } = MailServices.UnmarkedFolders;

    /// <summary>密碼欄位的 Key。每家一個，換服務時才不會把密碼送到別家。</summary>
    public string PasswordKey => Key + "Password";

    public string SignInName(string account) =>
        account.Split('@') is [var name, var domain] && BareNameDomains.Contains(domain, StringComparer.OrdinalIgnoreCase) ? name : account;

    public string Password(string text) => IsGeneratedPassword ? string.Concat(text.Where(c => !char.IsWhiteSpace(c))) : text;
}

/// <summary>認得的信箱服務。以後加一家只要多一筆。</summary>
internal static class MailServices
{
    // iCloud、Yahoo 和其他主機沒有標記號時用的名稱
    internal static readonly FolderRules UnmarkedFolders = new()
    {
        TrashNames = [.. FolderRules.Default.TrashNames, "Deleted Messages"],
        JunkNames = [.. FolderRules.Default.JunkNames, "Bulk"],
        OtherNames = [.. FolderRules.Default.OtherNames, "Sent Messages", "Draft"],
    };

    public static MailService Gmail { get; } = new("gmail", "Gmail")
    {
        Host = "imap.gmail.com",
        Web = new("https://mail.google.com/mail/"),
        PasswordLabel = "應用程式密碼",
        PasswordHelp = "在 Google 帳號的「應用程式密碼」產生，要先開兩步驟驗證。",

        // 裡面是 Gmail 自己的資料夾，有的沒有標記號，都是別處已經有的信
        Folders = new() { HiddenRoots = ["[Gmail]", "[Google Mail]"] },
    };

    public static MailService Other { get; } = new("other", "其他");

    public static IReadOnlyList<MailService> All { get; } =
    [
        Gmail,
        new("icloud", "iCloud")
        {
            Host = "imap.mail.me.com",
            Web = new("https://www.icloud.com/mail"),
            PasswordLabel = "App 專用密碼",
            PasswordHelp = "在 Apple 帳號的「App 專用密碼」產生，要先開雙重認證。",
            BareNameDomains = ["icloud.com", "me.com", "mac.com"],
        },
        new("yahoo", "Yahoo")
        {
            Host = "imap.mail.yahoo.com",
            Web = new("https://mail.yahoo.com"),
            PasswordLabel = "應用程式密碼",
            PasswordHelp = "在 Yahoo 帳號的安全性設定產生。",
        },
        Other,
    ];

    public static MailService Of(string key) => All.FirstOrDefault(s => s.Key == key) ?? Gmail;
}
