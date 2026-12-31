using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DeskNotifier.Plugins.Mail2000.Imap;

namespace DeskNotifier.Plugins.Mail2000.Rules;

/// <summary>一封信的一個附件在哪裡。</summary>
/// <param name="MessageId">信搬到別的資料夾時，用這個去找。沒有的話是 null。</param>
/// <param name="Section">IMAP 的段落編號，例如 "2"。</param>
/// <param name="Encoding">Content-Transfer-Encoding，例如 base64。沒有時是 null。</param>
/// <param name="Look">檔名、大小和 MD5 的雜湊，看 <see cref="LookOf"/>。</param>
internal sealed record MailFile(TrackedMail Mail, string? MessageId, string Section, string? Encoding, string Look)
{
    public MailFile(TrackedMail mail, string? messageId, MailAttachment attachment) : this(mail, messageId, attachment.Section, attachment.TransferEncoding, LookOf(attachment))
    {
    }

    /// <summary>交給主程式存著的代號，下載時用 <see cref="Parse"/> 讀回來。</summary>
    public string Reference => JsonSerializer.Serialize<string?[]>(
        [Mail.UidValidity.ToString(CultureInfo.InvariantCulture), Mail.Uid.ToString(CultureInfo.InvariantCulture), Section, Encoding, MessageId, Mail.Folder, Look]);

    /// <summary>
    /// 信搬走之後，確認找到的是同一個附件。Message-ID 是寄件人寫的，別人可以寄一封一樣的，所以還要看檔名、大小和 MD5。
    /// 檔名可能很長，代號有長度上限，只留雜湊。
    /// </summary>
    public static string LookOf(MailAttachment attachment) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{attachment.Size}|{attachment.Md5}|{attachment.Name}"))));

    /// <returns>不是這個插件寫的代號是 null。</returns>
    public static MailFile? Parse(string reference)
    {
        try
        {
            return JsonSerializer.Deserialize<string?[]>(reference) is [{ } validity, { } uid, { Length: > 0 } section, var encoding, var messageId, { Length: > 0 } folder, { Length: > 0 } look]
                && uint.TryParse(validity, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && uint.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var u)
                && section.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')
                ? new MailFile(new TrackedMail(folder, v, u), messageId, section, encoding, look) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>下載信件的附件，不會把信標成已讀。</summary>
internal static class MailFiles
{
    /// <returns>寫完是 true。信已經刪掉是 false。</returns>
    public static async Task<bool> SaveAsync(IMailServer server, MailFile file, Stream destination, CancellationToken ct)
    {
        if (await server.SaveAttachmentAsync(file.Mail, file.Section, file.Encoding, destination, ct)) return true;
        if (string.IsNullOrEmpty(file.MessageId)) return false;

        // 收到通知之後信被搬走了。最常見的是刪掉，所以先看資源回收筒
        var folders = (await server.ListFoldersAsync(ct)).Where(f => f.CanOpen).OrderByDescending(f => f.Role == FolderRole.Trash).ThenByDescending(f => f.Role == FolderRole.Inbox);
        foreach (var folder in folders)
        {
            var found = await server.FindAsync(folder.FullName, file.MessageId, ct);
            if (found.Count == 0 || await server.GetStructuresAsync(folder.FullName, [.. found.Select(m => m.Uid)], ct) is not { } mails) continue;
            if (found.FirstOrDefault(m => mails.GetValueOrDefault(m.Uid)?.Attachments.Any(a => a.Section == file.Section && MailFile.LookOf(a) == file.Look) == true) is { } moved)
                return await server.SaveAttachmentAsync(moved, file.Section, file.Encoding, destination, ct);
        }

        return false;
    }
}
