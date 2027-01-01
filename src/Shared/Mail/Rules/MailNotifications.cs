using System.Globalization;
using System.Text.RegularExpressions;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail.Rules;

internal static class MailNotifications
{
    public static readonly NotificationKind Kind = new("封", "新信");
    public static readonly NotificationKind JunkKind = new("封", "垃圾郵件");

    /// <summary>系統通知第二行最多幾個字，超過的加「…」。</summary>
    public const int PreviewLength = 100;

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>標題是寄件者的名稱和 email，內文是主旨。內文開頭等抓到信件內容再用 <see cref="WithContent"/> 加。</summary>
    public static NotificationItem Create(string id, MailSummary mail, Uri openUri, bool isJunk = false)
    {
        var title = SenderText.Create(mail.FromName, mail.FromAddress);
        var subject = string.IsNullOrWhiteSpace(mail.Subject) ? "（沒有主旨）" : mail.Subject;
        if (isJunk) subject = $"[垃圾郵件] {subject}";

        // IsCatchUp 在這裡一律 false，PollingNotifierPlugin 會依補漏的階段蓋掉
        return new NotificationItem(id, title, subject, mail.SentAt ?? mail.ReceivedAt, openUri, isJunk ? JunkKind : Kind, false);
    }

    /// <summary>
    /// 帶上閱讀畫面的內容，內文第二行放信件內文的開頭。沒有內文時放第一個附件的名稱，例如「報價單.pdf +2」。
    /// 兩個都沒有就只有主旨那一行。
    /// </summary>
    /// <param name="plainText">內文的純文字。Markdown 的內文不能直接放，不然清單那一行會看到 ** 和網址。</param>
    public static NotificationItem WithContent(NotificationItem item, MessageContent content, string plainText)
    {
        var preview = Preview(content, plainText);
        return item with { Content = content, Body = preview.Length == 0 ? item.Body : $"{item.Body}\n{preview}" };
    }

    private static string Preview(MessageContent content, string plainText)
    {
        var text = Spaces.Replace(plainText, " ").Trim();
        if (text.Length > 0) return Cut(text);

        var attachments = content.Attachments;
        if (attachments.Count == 0) return "";
        return attachments.Count == 1 ? attachments[0].Name : $"{attachments[0].Name} +{attachments.Count - 1}";
    }

    // 照使用者看到的字數算，emoji 這種兩個 char 的字不會被切一半
    private static string Cut(string text)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements <= PreviewLength ? text : info.SubstringByTextElements(0, PreviewLength) + "…";
    }
}

/// <summary>跳過、還沒讀的信。要靠它在使用者讀了之後收掉通知。</summary>
internal sealed record TrackedMail(string Folder, uint UidValidity, uint Uid)
{
    // 資料夾名稱放最後：前兩段是數字，資料夾名稱裡有冒號也不會和別的信撞在一起。不放主旨和寄件人
    public string Id => $"{UidValidity}:{Uid}:{Folder}";

    /// <summary>從 <see cref="Id"/> 讀回來。格式不對就是 null。</summary>
    public static TrackedMail? TryParse(string? id) =>
        id?.Split(':', 3) is [var validity, var uid, { Length: > 0 } folder]
        && uint.TryParse(validity, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
        && uint.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var u)
            ? new TrackedMail(folder, v, u)
            : null;
}
