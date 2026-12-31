using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Rules;

internal static class NotificationFactory
{
    /// <param name="sourceOf">留言裡的圖片和影片從哪裡抓。</param>
    public static NotificationItem Create(Uri server, Happening what, MediaLinks.SourceOf sourceOf, Action<string> log)
    {
        var (preview, content) = MarkdownContents.Of(what.Text, sourceOf, log);
        return new NotificationItem(
            what.Id, what.Title, Contents.Body(what.Subject, preview), what.At, new Uri(server, what.Path), GitHubTopics.KindOf(what.Topic), IsCatchUp: false)
        {
            Content = content,
        };
    }
}
