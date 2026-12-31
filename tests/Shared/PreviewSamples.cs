using System.Text.Json;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins;

/// <summary>插件的 preview.json 裡「通知的樣子」，和插件真正送出的通知比對用。通知的寫法改了，忘了改範例就會被測試擋下來。</summary>
internal static class PreviewSamples
{
    /// <param name="project">src 底下的專案名稱，例如 Mattermost。</param>
    public static List<(string Title, string Body)> Of(string project)
    {
        using var preview = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProjectVersion.RepositoryRoot(), "src", project, "preview.json")));
        return [.. preview.RootElement.GetProperty("samples").EnumerateArray().Select(s => (s.GetProperty("title").GetString()!, s.GetProperty("body").GetString()!))];
    }

    /// <summary>通知在收件夾那一列的樣子：主程式把兩行內文接成一行。</summary>
    public static (string Title, string Body) LineOf(NotificationItem item) => (item.Title, item.Body.Replace('\n', ' '));
}
