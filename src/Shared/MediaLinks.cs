using System.Net;
using System.Text.RegularExpressions;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins;

/// <summary>從留言的 Markdown 找出圖片和影片，整理成閱讀畫面看得懂的寫法。程式碼裡的不動。</summary>
internal static partial class MediaLinks
{
    // 瀏覽器播得出來的，和主程式認的一樣
    private static readonly string[] VideoExtensions = [".mp4", ".m4v", ".mov", ".webm", ".ogv"];

    /// <summary>一個圖片或影片從哪裡來。</summary>
    /// <param name="Address">Markdown 裡要寫的網址。沒有顯示時，使用者可以點它。</param>
    /// <param name="Reference">之後下載用的代號。null 是不抓，例如別的網站的。</param>
    /// <param name="Name">檔名，不知道是空字串。</param>
    /// <param name="Kind">圖片還是影片。</param>
    internal sealed record Source(string Address, string? Reference = null, string Name = "", ContentMediaKind Kind = ContentMediaKind.Image);

    /// <summary>留言裡寫的網址要從哪裡抓。</summary>
    /// <param name="address">留言裡寫的網址。</param>
    /// <param name="isAlone">不是圖片的寫法，是單獨一行的網址。</param>
    /// <returns>單獨一行的網址不是影片時是 null，維持原樣。圖片的寫法一定要回傳。</returns>
    internal delegate Source? SourceOf(string address, bool isAlone);

    /// <summary>檔名看起來是影片。</summary>
    public static bool IsVideo(string name) => VideoExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>&lt;img&gt;</c> 改成 <c>![替代文字](網址)</c>，拿掉 GitLab 接在後面的 <c>{width=… height=…}</c>。
    /// 閱讀畫面不認得這兩種寫法，會把原文顯示出來。
    /// </summary>
    public static (string Markdown, IReadOnlyList<ContentMedia> Media) Find(string markdown, SourceOf sourceOf)
    {
        var media = new Dictionary<string, ContentMedia>();
        var text = Rewrite(markdown, sourceOf, (alt, source) =>
        {
            var shown = source.Address.Replace(" ", "%20", StringComparison.Ordinal).Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);
            if (source.Reference is { } reference && Plain().IsMatch(shown)) media.TryAdd(shown, new ContentMedia(shown, reference, source.Name, source.Kind));
            return $"![{alt}]({shown})";
        });
        return (text, [.. media.Values]);
    }

    /// <summary>系統通知和清單那一行用的：寫成「[圖片]」「[影片]」。</summary>
    public static string ForPreview(string markdown, SourceOf sourceOf) =>
        Rewrite(markdown, sourceOf, (_, source) => source.Kind == ContentMediaKind.Video ? "[影片]" : "[圖片]");

    private static string Rewrite(string markdown, SourceOf sourceOf, Func<string, Source, string> write)
    {
        var lines = markdown.Split('\n');
        var inFence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var start = lines[i].AsSpan().TrimStart();
            if (start.StartsWith("```", StringComparison.Ordinal) || start.StartsWith("~~~", StringComparison.Ordinal)) inFence = !inFence;
            else if (!inFence && Alone().Match(lines[i]) is { Success: true } alone && sourceOf(alone.Groups[1].Value, true) is { } video) lines[i] = write("", video);
            else if (!inFence) lines[i] = Image().Replace(lines[i], found => Convert(found, (alt, address) => write(alt, sourceOf(address, false) ?? new Source(address))));
        }

        return string.Join('\n', lines);
    }

    private static string Convert(Match found, Func<string, string, string> write)
    {
        if (found.Groups["address"] is { Success: true } address) return write(found.Groups["alt"].Value, address.Value);
        if (found.Groups["tag"] is not { Success: true } tag) return found.Value;

        var attributes = Attribute().Matches(tag.Value).DistinctBy(a => a.Groups["name"].Value.ToLowerInvariant())
            .ToDictionary(a => a.Groups["name"].Value.ToLowerInvariant(), a => WebUtility.HtmlDecode(a.Groups["value"].Value));
        return attributes.GetValueOrDefault("src") is { Length: > 0 } source ? write(TextTools.EscapeMarkdown(attributes.GetValueOrDefault("alt", "")), source) : found.Value;
    }

    // 內容是別人寫的，每一段都限制長度，才不會有人故意讓它跑很久。行內程式碼也要認，才知道哪裡不能動
    [GeneratedRegex("""
        (?<code>`[^`]{1,1000}`)
        | !\[(?<alt>[^\[\]]{0,500})\]\((?<address>[^\s()]{1,2000})(?:\s{1,5}"[^"]{0,500}")?\)(?:\{(?:\s*(?:width|height)=[^\s{}]{1,20}){1,2}\s*\})?
        | (?<tag><img\s[^<>]{1,3000}>)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Image();

    [GeneratedRegex("""(?<![\w-])(?<name>src|alt)\s{0,5}=\s{0,5}(?:"(?<value>[^"]*)"|'(?<value>[^']*)')""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^ {0,3}(https://[^\s()<>]{1,2000})\s*$")]
    private static partial Regex Alone();

    // Markdown 會把 \_ 和 &amp; 解成別的字，主程式拿到的網址就和這裡的不一樣
    [GeneratedRegex(@"^[^\s\\&<>]+$")]
    private static partial Regex Plain();
}
