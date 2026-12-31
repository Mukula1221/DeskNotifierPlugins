using System.Globalization;
using System.Text.RegularExpressions;
using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Rules;

/// <summary>留言裡上傳到 GitLab 的圖片和影片，要從哪裡抓。</summary>
internal static partial class Uploads
{
    /// <param name="server">GitLab 的首頁網址，結尾有斜線。</param>
    /// <param name="project">留言在哪個專案，不屬於專案的是 null。</param>
    /// <returns>別的網站的不抓。影片和圖片同一種寫法，看副檔名。</returns>
    public static MediaLinks.SourceOf In(Uri server, Project? project) => (address, isAlone) =>
    {
        if (isAlone) return null;
        var home = server.AbsoluteUri;
        var path = address.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? address[(home.Length - 1)..] : address;
        var kind = MediaLinks.IsVideo(path) ? ContentMediaKind.Video : ContentMediaKind.Image;
        if (Written().Match(path) is not { Success: true } found) return new MediaLinks.Source(address, Kind: kind);

        // 貼圖時 GitLab 只寫 /uploads/…，要補成完整的網址，沒顯示時才點得開
        var (given, secret, name) = (found.Groups["project"], found.Groups["secret"].Value, found.Groups["name"].Value);
        if (!given.Success && project is null) return new MediaLinks.Source(address, Kind: kind);
        var projectId = given.Success ? long.Parse(given.Value, CultureInfo.InvariantCulture) : project!.Id;
        var place = given.Success ? $"-/project/{given.Value}" : string.Join('/', project!.Path.Split('/').Select(Uri.EscapeDataString));
        var upload = new Upload(projectId, secret, Uri.UnescapeDataString(name));
        return new MediaLinks.Source($"{home}{place}/uploads/{secret}/{name}", upload.Reference, upload.Name, kind);
    };

    [GeneratedRegex("^(?:/-/project/(?<project>[0-9]{1,18}))?/uploads/(?<secret>[0-9a-f]{32})/(?<name>[^/?#]{1,500})$")]
    private static partial Regex Written();
}
