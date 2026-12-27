using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Rules;

internal static class NotificationFactory
{
    public static NotificationItem Create(Uri server, Happening what, Action<string> log)
    {
        var preview = Contents.Convert(() => TextTools.Preview(PlainText.FromMarkdown(what.Text)), () => "", log);
        return new NotificationItem(
            what.Id, what.Title, Contents.Body(what.Subject, preview), what.At, new Uri(server, what.Path), GitHubTopics.KindOf(what.Topic), IsCatchUp: false)
        {
            Content = Contents.Markdown(what.Text),
        };
    }
}
