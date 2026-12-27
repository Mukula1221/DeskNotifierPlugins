using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Rules;

internal static class NotificationFactory
{
    public static NotificationItem Create(Uri server, Happening what) => new(
        what.Id, what.Title, Contents.Body(what.Subject, TextTools.Preview(PlainText.FromMarkdown(what.Text))), what.At, new Uri(server, what.Path), GitHubTopics.KindOf(what.Topic), IsCatchUp: false)
    {
        Content = Contents.Markdown(what.Text),
    };
}
