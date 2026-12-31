using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>組通知的標題、內文和閱讀畫面的內容（設計「通知的寫法」）。標題不加「Jira：」，主程式會加。</summary>
internal static class NotificationFactory
{
    // 主程式只留內文前 20,000 字。先截短，幾百萬字的留言才不會花很久轉換
    private const int MaxHtml = 256 * 1024;

    /// <param name="topics">打開的那幾種，標題用第一個。</param>
    /// <param name="address">組出這張單的網址，參數是留言的編號。</param>
    /// <param name="attachments">這張單的附件，內文裡的圖片從這裡找。</param>
    public static NotificationItem Create(
        Issue issue, Happening what, IReadOnlyList<JiraTopic> topics, JiraUser me, Func<string?, Uri> address, Attachments attachments, Action<string> log)
    {
        var chosen = what.Changes.Where(c => topics.Contains(Fields.TopicOf(c, me))).ToList();
        var (markdown, plain) = what.Comment is { } comment ? Convert(comment.Html, comment.Body, attachments, log)
            : what.IsCreation || topics[0] == JiraTopic.Mentioned ? Convert(issue.DescriptionHtml, issue.Description, attachments, log) : ("", "");
        var preview = plain.Length > 0 ? TextTools.Preview(plain)
            : topics[0] == JiraTopic.Assigned ? ""
            : topics[0] == JiraTopic.Status ? Fields.Show(chosen.Find(c => c.Field == "status") ?? chosen[0])
            : Summarize([.. chosen.GroupBy(Fields.NameOf)]);

        // 閱讀畫面列出每一項改動，沒打開的也列，看得到完整的經過
        var list = string.Join('\n', what.Changes.Select(c => $"- **{TextTools.EscapeMarkdown(Fields.NameOf(c))}**：{TextTools.EscapeMarkdown(Fields.Show(c))}"));
        return new NotificationItem(
            what.Id, TitleOf(issue, what, topics[0], chosen), Contents.Body(issue.Summary, preview), what.At, address(what.Comment?.Id), JiraTopics.KindOf(topics[0]), IsCatchUp: false)
        {
            Content = ContentOf(list.Length > 0 && markdown.Length > 0 ? $"{list}\n\n{markdown}" : list + markdown, attachments),
        };
    }

    // 沒有文字、只有附件的也要看得到附件
    private static MessageContent? ContentOf(string markdown, Attachments attachments)
    {
        var content = Contents.Markdown(markdown, attachments.Found);
        return attachments.All is { Count: > 0 } all ? (content ?? new MessageContent("", ContentFormat.Markdown)) with { Attachments = all } : content;
    }

    private static string TitleOf(Issue issue, Happening what, JiraTopic topic, List<FieldChange> chosen)
    {
        var who = what.Author?.DisplayName is { Length: > 0 } name ? name : "有人";
        return topic switch
        {
            JiraTopic.Assigned => $"{who} 把 {issue.Key} 指派給你",
            JiraTopic.Mentioned => $"{who} 在 {issue.Key} 提到你",
            JiraTopic.Status when chosen.Find(c => c.Field == "status") is { } status => $"{who} 把 {issue.Key} 改成「{status.ToText}」",
            JiraTopic.Comments => $"{who} 在 {issue.Key} 留言",
            JiraTopic.Reassigned when chosen.Find(c => c.Field == "assignee") is { } assignee =>
                assignee.ToText.Length > 0 ? $"{who} 把 {issue.Key} 改指派給 {assignee.ToText}" : $"{who} 拿掉了 {issue.Key} 的負責人",
            _ => $"{who} 改了 {issue.Key} 的{Joined([.. chosen.Select(Fields.NameOf).Distinct()])}",
        };
    }

    // 標題已經寫了改哪個欄位，只有一個欄位時不用再寫一次名稱
    private static string Summarize(IReadOnlyList<IGrouping<string, FieldChange>> byName) => string.Join('、', byName.Select(g =>
        (byName.Count > 1 ? $"{g.Key}：" : "") + string.Join('、', g.Select(Fields.Show))));

    // 「的」後面直接接英文名稱時空一格，例如「的 Sprint」
    private static string Joined(IReadOnlyList<string> names) => (char.IsAscii(names[0][0]) ? " " : "") + string.Join('、', names);

    // 沒有轉好的 HTML，或轉換不了時，顯示 Jira 原本的文字
    private static (string Markdown, string Plain) Convert(string html, string raw, Attachments attachments, Action<string> log)
    {
        (string, string) Original() => (TextTools.EscapeMarkdownLines(raw), raw);
        return Contents.Convert(() =>
        {
            if (html.Length == 0) return Original();
            var converted = HtmlToMarkdown.Convert(html.Length > MaxHtml ? html[..MaxHtml] : html, attachments.Find);
            return (converted.Markdown, converted.PlainText);
        }, Original, log);
    }
}
