using System.Text.RegularExpressions;
using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>這張單的附件，和一則通知的內文裡有哪些。每則通知用一個新的。</summary>
/// <param name="server">Jira 的首頁網址，結尾有斜線。</param>
internal sealed partial class Attachments(Issue issue, Uri server)
{
    private readonly Dictionary<string, ContentMedia> _images = [];

    /// <summary>轉換內文時遇到的圖片。</summary>
    public IReadOnlyList<ContentMedia> Found => [.. _images.Values];

    /// <summary>整張單的附件，新的在前面。</summary>
    public IReadOnlyList<ContentAttachment> All =>
        [.. issue.Attachments.OrderByDescending(a => a.CreatedAt).Select(a => new ContentAttachment(a.Name, a.Size) { Reference = a.Reference })];

    /// <param name="source">Jira 轉好的 HTML 裡，<c>img</c> 的 <c>src</c>。</param>
    /// <returns>怎麼寫進內文。表情符號這類不是附件的是 null。</returns>
    public HtmlImage? Find(string source)
    {
        if (OfAttachment().Match(source) is { Success: true } found && issue.Attachments.FirstOrDefault(a => a.Id == found.Groups[1].Value) is { IsImage: true } attachment)
        {
            // 和 Jira 網頁上的下載網址一樣，圖片沒有顯示時可以點
            var address = Written($"{server.AbsoluteUri}secure/attachment/{attachment.Id}/{Uri.EscapeDataString(attachment.Name)}");
            _images.TryAdd(address, new ContentMedia(address, attachment.Reference, attachment.Name, ContentMediaKind.Image));
            return new HtmlImage(address, attachment.Name);
        }

        // 別的網站的圖片不抓，留一個連結
        return Uri.TryCreate(source, UriKind.Absolute, out var other) && other.Scheme == Uri.UriSchemeHttps && other.Host != server.Host ? new HtmlImage(Written(other.AbsoluteUri), "圖片") : null;
    }

    private static string Written(string address) => address.Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal).Replace("&", "&amp;", StringComparison.Ordinal);

    // 自架版是 /secure/attachment/77/… 或縮圖 /secure/thumbnail/77/…，雲端版是 /rest/api/3/attachment/content/77
    [GeneratedRegex("/(?:secure/(?:attachment|thumbnail)|rest/api/[0-9a-z]{1,10}/attachment/(?:content|thumbnail))/([0-9]{1,18})(?:[/?]|$)")]
    private static partial Regex OfAttachment();
}
