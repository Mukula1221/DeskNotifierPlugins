using System.Net;
using System.Text.RegularExpressions;
using DeskNotifier.Plugins.GitHub.Api;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Rules;

/// <summary>
/// 上傳到 GitHub 的圖片和影片，要從哪裡抓。留言裡的網址要登入網頁才看得到，token 沒有用，
/// 所以先問那一則轉成網頁的樣子，從裡面找簽章過的網址。簽章只有 5 分鐘，每次下載都要重新問。
/// </summary>
internal static partial class Attachments
{
    private const string PublicPlace = "https://user-images.githubusercontent.com/";
    private const string PublicKind = "public";
    private const string SignedKind = "signed";

    /// <param name="server">使用者填的網址。</param>
    /// <param name="textId">圖片在哪一則裡面，沒有的話都不抓。</param>
    /// <returns>別的網站的，和自己架的 GitHub 不抓。</returns>
    public static MediaLinks.SourceOf In(Uri server, string textId) => (address, isAlone) =>
    {
        // 影片上傳之後，留言裡是單獨一行的網址。圖片一定有 ![] 或 <img>
        var kind = isAlone ? ContentMediaKind.Video : ContentMediaKind.Image;
        if (server.Host == "github.com" && textId.Length > 0 && Uploaded().Match(address) is { Success: true } found)
            return new MediaLinks.Source(address, $"{SignedKind}|{found.Groups[1].Value}|{textId}", "", kind);
        if (isAlone) return null;

        // 2023 年以前上傳的，誰都看得到
        return server.Host == "github.com" && address.StartsWith(PublicPlace, StringComparison.Ordinal)
            ? new MediaLinks.Source(address, $"{PublicKind}|{address}", NameIn(address))
            : new MediaLinks.Source(address);
    };

    /// <summary>用 <see cref="In"/> 給的代號下載。</summary>
    public static async Task<bool> SaveAsync(IGitHubApi api, string reference, Stream destination, CancellationToken ct)
    {
        // 主機寫死，就算代號被改過，也不能讓插件連到別的地方
        if (reference.Split('|', 2) is [PublicKind, var known])
            return known.StartsWith(PublicPlace, StringComparison.Ordinal) && Uri.TryCreate(known, UriKind.Absolute, out var old) && await api.SaveFileAsync(old, destination, ct);

        if (reference.Split('|', 3) is not [SignedKind, { Length: 36 } id, { Length: > 0 } textId]) return false;
        var html = await api.GetHtmlAsync(textId, ct);
        var signed = Signed().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).FirstOrDefault(a => a.Contains(id, StringComparison.OrdinalIgnoreCase));
        return signed is not null && Uri.TryCreate(signed, UriKind.Absolute, out var file) && await api.SaveFileAsync(file, destination, ct);
    }

    private static string NameIn(string address) => Uri.UnescapeDataString(address[(address.LastIndexOf('/') + 1)..].Split('?', '#')[0]);

    [GeneratedRegex("^https://github\\.com/(?:user-attachments/assets|[^/]{1,100}/[^/]{1,100}/assets/[0-9]{1,18})/([0-9a-f-]{36})$", RegexOptions.IgnoreCase)]
    private static partial Regex Uploaded();

    // 主機寫死，留言寫的人才不能讓插件連到別的地方
    [GeneratedRegex("src=\"(https://private-user-images\\.githubusercontent\\.com/[^\"]{1,4000})\"")]
    private static partial Regex Signed();
}
