using System.Globalization;
using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Rules;

/// <summary>組通知的標題、內文和網址（設計「通知的寫法」）。標題不加「GitLab：」，主程式會加。</summary>
internal static class NotificationFactory
{
    /// <param name="project">不屬於專案的事是 null。</param>
    public static NotificationItem Create(Uri server, Project? project, Happening what, Action<string> log)
    {
        var preview = Contents.Convert(() => TextTools.Preview(PlainText.FromMarkdown(what.Text)), () => "", log);

        // IsCatchUp 由 PollingNotifierPlugin 決定，這裡填什麼都會被蓋掉
        return new NotificationItem(
            what.Id, TitleOf(project, what), Contents.Body(what.Subject, preview), what.At, AddressOf(server, project, what), GitLabTopics.KindOf(what.Topic), IsCatchUp: false)
        {
            Content = Contents.Markdown(what.Text),
        };
    }

    private static string TitleOf(Project? project, Happening what)
    {
        var who = what.Author?.Name ?? "有人";
        var where = $"{project?.Name}{what.Item switch
        {
            { Kind: ItemKind.MergeRequest, Iid: var iid } => $"!{iid}",
            { Iid: var iid } => $"#{iid}",
            _ => what.NotedOn switch
            {
                "Commit" => " 的 commit",
                "Snippet" or "ProjectSnippet" => " 的 snippet",
                "DesignManagement::Design" => " 的設計圖",
                "WikiPage::Meta" => " 的 wiki",
                _ => "",
            },
        }}";
        return what.Verb switch
        {
            Verb.AskReview => $"{who} 請你 review {where}",
            Verb.AskApproval => $"{who} 請你核准 {where}",
            Verb.Assign => $"{who} 把 {where} 指派給你",
            Verb.Mention => $"{who} 在 {where} 提到你",
            Verb.Comment => $"{who} 在 {where} 留言",
            Verb.Approve => $"{who} 核准 {where}",
            Verb.RequestChanges => $"{who} 要求修改 {where}",
            Verb.Review => $"{who} 審查了 {where}",
            Verb.Open => $"{who} 開了 {where}",
            Verb.Close => $"{who} 關閉 {where}",
            Verb.Merge => $"{who} 合併 {where}",
            Verb.Reopen => $"{who} 重新打開 {where}",
            Verb.Push => $"{who} 推了新的 commit 到 {where}",
            Verb.CannotMerge => $"{where} 不能合併",
            Verb.LeaveMergeTrain => $"{where} 被移出 merge train",
            Verb.PipelineFailed => $"{where} 的 pipeline 失敗",
            Verb.PipelineFixed => $"{where} 的 pipeline 修好了",
            Verb.PipelineSucceeded => $"{where} 的 pipeline 成功",
            Verb.AskAccess => $"{who} 申請加入",
            Verb.KeyExpired => "SSH key 過期了",
            Verb.KeyExpiring => "SSH key 快到期",
            _ => "有新的待辦",
        };
    }

    // 主機一律用使用者填的，只有路徑照 GitLab 的
    private static Uri AddressOf(Uri server, Project? project, Happening what)
    {
        var path = project is null ? "" : string.Join('/', project.Path.Split('/').Select(Uri.EscapeDataString));
        return (project, what) switch
        {
            (not null, { PipelineId: > 0 }) => new Uri(server, $"{path}/-/pipelines/{Number(what.PipelineId)}"),
            (not null, { Item: { } item }) => new Uri(server,
                $"{path}/-/{(item.Kind == ItemKind.MergeRequest ? "merge_requests" : "issues")}/{Number(item.Iid)}{(what.NoteId > 0 ? $"#note_{Number(what.NoteId)}" : "")}"),
            _ => PathOnServer(server, what.Address) ?? (project is null ? server : new Uri(server, path)),
        };
    }

    private static Uri? PathOnServer(Uri server, string address)
    {
        try
        {
            return Uri.TryCreate(address, UriKind.Absolute, out var given)
                ? new Uri(new Uri(server.GetLeftPart(UriPartial.Authority)), given.GetComponents(UriComponents.PathAndQuery | UriComponents.Fragment, UriFormat.UriEscaped))
                : null;
        }
        catch (Exception e) when (e is UriFormatException or IndexOutOfRangeException)
        {
            // 網址裡有改變文字方向的字時，Uri 會丟這兩種例外（writing-plugins.md「安全要注意什麼」）
            return null;
        }
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
