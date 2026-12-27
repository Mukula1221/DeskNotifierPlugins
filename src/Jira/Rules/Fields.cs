using System.Globalization;
using DeskNotifier.Plugins.Jira.Api;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>Jira 的欄位歸在哪一種事、中文叫什麼、改動怎麼寫。</summary>
internal static class Fields
{
    private const string Nothing = "無";

    // 看板上拖拉排序，拖一次可能動到很多張單
    public static bool IsIgnored(FieldChange change) => change.Field == "Rank";

    /// <summary>一次可以有好幾個值的欄位，Jira 記的是「加上這個」「拿掉那個」，不是從舊的變成新的。</summary>
    public static bool HasManyValues(FieldChange change) => change.Field is "Fix Version" or "Version" or "Component" or "Attachment" or "Link" or "RemoteIssueLink";

    public static JiraTopic TopicOf(FieldChange change, JiraUser me) => change.Field switch
    {
        "assignee" => IsMe(change.To, me) ? JiraTopic.Assigned : JiraTopic.Reassigned,
        "status" or "resolution" => JiraTopic.Status,
        "priority" or "duedate" => JiraTopic.Priority,
        "Fix Version" or "Sprint" => JiraTopic.Version,
        "summary" or "description" => JiraTopic.Content,
        "Attachment" => JiraTopic.Attachment,
        _ => JiraTopic.Other,
    };

    /// <summary>內建的欄位才有中文，公司自訂的照 Jira 上的名稱。</summary>
    public static string NameOf(FieldChange change) => change.Field switch
    {
        "status" => "狀態",
        "resolution" => "解決結果",
        "assignee" => "負責人",
        "reporter" => "報告人",
        "priority" => "優先度",
        "duedate" => "到期日",
        "Fix Version" => "修復版本",
        "Version" => "影響版本",
        "summary" => "標題",
        "description" => "描述",
        "Attachment" => "附件",
        "labels" => "標籤",
        "Component" => "模組",
        "Link" or "RemoteIssueLink" => "連結",
        "issuetype" => "類型",
        _ => change.Field,
    };

    /// <summary>例如「中 → 高」「加上 1.2」。</summary>
    public static string Show(FieldChange change)
    {
        // 整篇說明貼出來太長，看單子比較清楚
        if (change.Field is "description" or "environment") return "改過了";

        // 自架版的到期日文字是「2026-12-31 00:00:00.0」，編號那一欄才是日期
        var (from, to) = change.Field == "duedate" ? (DateOf(change.From, change.FromText), DateOf(change.To, change.ToText)) : (change.FromText, change.ToText);
        from = TextTools.Preview(from);
        to = TextTools.Preview(to);
        return HasManyValues(change) && from.Length == 0 ? $"加上 {to}"
            : HasManyValues(change) && to.Length == 0 ? $"拿掉 {from}"
            : $"{(from.Length > 0 ? from : Nothing)} → {(to.Length > 0 ? to : Nothing)}";
    }

    public static bool IsMe(string id, JiraUser me) =>
        id.Length > 0 && (string.Equals(id, me.Id, StringComparison.OrdinalIgnoreCase) || string.Equals(id, me.Name, StringComparison.OrdinalIgnoreCase));

    private static string DateOf(string id, string text) => DateOnly.TryParseExact(id, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? id : text;
}
