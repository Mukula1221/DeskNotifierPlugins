using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000.Rules;

internal static class MailNotifications
{
    public static readonly NotificationKind Kind = new("封", "新信");

    /// <param name="folderPath">FolderSelection.DisplayPath；收件夾傳 null。</param>
    public static NotificationItem Create(string id, MailSummary mail, string? folderPath, Uri openUri)
    {
        var title = FirstNonBlank(mail.FromName, mail.FromAddress) ?? "";
        var subject = string.IsNullOrWhiteSpace(mail.Subject) ? "（沒有主旨）" : mail.Subject;
        var body = folderPath is null ? subject : $"[{folderPath}] {subject}";

        // IsCatchUp 在這裡一律 false，PollingNotifierPlugin 會依補漏的階段蓋掉
        return new NotificationItem(id, title, body, mail.SentAt ?? mail.ReceivedAt, openUri, Kind, false);
    }

    private static string? FirstNonBlank(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}

/// <summary>跳過、還沒讀的信。要靠它在使用者讀了之後收掉通知。</summary>
internal sealed record TrackedMail(string Folder, uint UidValidity, uint Uid)
{
    // 資料夾名稱放最後：前兩段是數字，資料夾名稱裡有冒號也不會和別的信撞在一起。不放主旨和寄件人
    public string Id => $"{UidValidity}:{Uid}:{Folder}";
}
