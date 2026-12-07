using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.PluginSdk;
using MimeKit.Text;

namespace DeskNotifier.Plugins.Mail2000.Rules;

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
    /// <exception cref="FormatException">HTML 轉不成文字，例如巢狀太深。</exception>
    public static MessageContent? Create(MailStructure structure, FetchedText? text)
    {
        var body = text is null || structure.Text is not { } part ? "" : part.IsHtml ? HtmlToText(text.Text) : text.Text;
        if (string.IsNullOrWhiteSpace(body) && structure.Attachments.Count == 0) return null;

        return new MessageContent(body, ContentFormat.PlainText)
        {
            Attachments = [.. structure.Attachments.Select(a => new ContentAttachment(a.Name, a.Size))],
            IsTruncated = text is not null && structure.Text!.Octets > text.Bytes,
        };
    }

    // 連結寫成「文字 (網址)」，閱讀畫面會把網址變成連結。圖片只留替代文字，不會去抓
    private static string HtmlToText(string html) => new HtmlToText
    {
        OutputLinkUrls = true,
        OutputImageAltText = true,
        MaxInputLength = 262_144,
    }.Convert(html);
}
