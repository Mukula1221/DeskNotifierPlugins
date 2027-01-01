using System.Globalization;
using DeskNotifier.Plugins.Mail.Imap;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>使用者填的收信主機，例如 imap.example.com 或 imap.example.com:1993。</summary>
internal static class MailHost
{
    // 微軟不收密碼，送出去一定失敗，要選 Outlook 用瀏覽器登入
    private static readonly string[] OutlookHosts = ["outlook.office365.com", "imap-mail.outlook.com"];

    /// <returns>主機和 port，沒寫 port 就是 993。看不懂是 null。</returns>
    public static (string Host, int Port)? Parse(string text)
    {
        if (text.Trim().Split(':') is not [var host, .. { Length: <= 1 } rest] || Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4)) return null;
        if (rest is not [var written]) return (host, ImapMailServer.DefaultPort);
        return int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? (host, port) : null;
    }

    public static bool IsOutlook(string host) => OutlookHosts.Contains(host.TrimEnd('.'), StringComparer.OrdinalIgnoreCase);
}
