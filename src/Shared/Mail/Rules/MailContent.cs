using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.PluginSdk;
using MimeKit.Text;

namespace DeskNotifier.Plugins.Mail.Rules;

/// <param name="PlainText">清單那一行和系統通知用的文字。HTML 的信是轉換時一起產生的純文字，不是 Markdown 原文。</param>
internal sealed record MailBody(MessageContent Content, string PlainText);

/// <summary>閱讀畫面看的信件內文：文字段落的開頭和附件清單。</summary>
internal static class MailContent
{
    /// <summary>一輪要跳的信在這個數字以內，每封抓 <see cref="NormalBytes"/>，超過的話（通常是補漏）每封抓 <see cref="CatchUpBytes"/>。</summary>
    public const int ManyMails = 20;

    public const int NormalBytes = 256 * 1024;

    public const int CatchUpBytes = 32 * 1024;

    /// <summary>一輪所有內文合計最多抓幾個 bytes，超過後面的信不帶內文。</summary>
    public const long MaxRoundBytes = 16L * 1024 * 1024;

    /// <summary>沒有文字也沒有附件時回傳 null。</summary>
    /// <param name="text">抓到的文字段落。沒有文字段落時是 null。</param>
    /// <param name="mail">是哪一封，下載附件時用。</param>
    /// <param name="messageId">信搬走之後用這個找，沒有是 null。</param>
    /// <param name="isJunk">垃圾郵件：只給純文字，看得到連結真正的網址，附件只列出來不能下載。</param>
    /// <exception cref="FormatException">HTML 轉不成文字，例如巢狀太深。</exception>
    public static MailBody? Create(MailStructure structure, FetchedText? text, TrackedMail mail, string? messageId, bool isJunk = false)
    {
        var (body, plainText, format, isCut) = ("", "", ContentFormat.PlainText, false);
        if (text is not null && structure.Text is { IsHtml: true })
        {
            var converted = TryMarkdown(text.Text);
            if (converted is not null && !isJunk)
            {
                (body, plainText, format, isCut) = (converted.Markdown, converted.PlainText, ContentFormat.Markdown, converted.IsTruncated);
            }
            else
            {
                var plain = HtmlToPlainText(text.Text);
                (body, plainText) = (plain, converted?.PlainText ?? plain);
            }
        }
        else if (text is not null && structure.Text is not null)
        {
            (body, plainText) = (text.Text, text.Text);
        }
        if (string.IsNullOrWhiteSpace(body) && structure.Attachments.Count == 0) return null;

        var content = new MessageContent(body, format)
        {
            Attachments = [.. structure.Attachments.Select(a => isJunk ? new ContentAttachment(a.Name, a.Size) : new ContentAttachment(a.Name, a.Size)
            {
                Reference = new MailFile(mail, messageId, a).Reference, Checksum = a.Md5 is { } md5 ? new ContentChecksum("MD5", md5) : null,
            })],
            IsTruncated = isCut || (text is not null && structure.Text!.Octets > text.Bytes),
        };
        return new MailBody(content, plainText);
    }

    // Markdown 的轉換只收 256 層巢狀，MimeKit 的 HtmlToText 收到 4096 層。介於中間的信照 1.0.0 顯示純文字
    private static ConvertedHtml? TryMarkdown(string html)
    {
        try
        {
            return HtmlToMarkdown.Convert(html);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // 連結寫成「文字 (網址)」，閱讀畫面會把網址變成連結。圖片只留替代文字，不會去抓
    private static string HtmlToPlainText(string html) => new HtmlToText
    {
        OutputLinkUrls = true,
        OutputImageAltText = true,
        MaxInputLength = 262_144,
    }.Convert(html);
}
