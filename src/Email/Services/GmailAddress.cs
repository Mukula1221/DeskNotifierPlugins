using System.Globalization;
using DeskNotifier.Plugins.Mail.Imap;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>Gmail 網頁版的網址。</summary>
internal static class GmailAddress
{
    /// <summary>直接打開那一封信。垃圾郵件打不開單獨一封，改開垃圾郵件的清單。</summary>
    public static Uri Of(string account, MailSummary mail, bool isJunk)
    {
        // 帶上帳號，瀏覽器登入好幾個 Google 帳號時才會打開對的信箱
        var email = account.Contains('@') ? account : account + "@gmail.com";
        var place = isJunk ? "#spam" : mail.GmailId is > 0 and var id ? string.Create(CultureInfo.InvariantCulture, $"#all/{id:x}") : "";
        return new Uri($"https://mail.google.com/mail/?authuser={Uri.EscapeDataString(email)}{place}");
    }
}
