using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins;

/// <summary>留言本來就是 Markdown 的服務（GitLab、GitHub），把留言變成通知的預覽和內文。</summary>
internal static class MarkdownContents
{
    /// <summary>留言轉換不了時，預覽是空的，內文照原文顯示。</summary>
    /// <param name="sourceOf">留言裡的圖片和影片從哪裡抓。</param>
    public static (string Preview, MessageContent? Content) Of(string text, MediaLinks.SourceOf sourceOf, Action<string> log) => Contents.Convert(
        () =>
        {
            var (markdown, media) = MediaLinks.Find(text, sourceOf);
            return (TextTools.Preview(PlainText.FromMarkdown(MediaLinks.ForPreview(text, sourceOf))), Contents.Markdown(markdown, media));
        },
        () => ("", Contents.Markdown(text)), log);
}
