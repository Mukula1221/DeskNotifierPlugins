using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>設定欄位「哪些單」。</summary>
internal enum JiraRole
{
    Assignee,
    Reporter,
    Watcher,
}

/// <summary>「要通知的事」的每一種。順序就是標題用哪一種的優先順序：一次改了好幾樣時，標題寫最前面的那一種。</summary>
internal enum JiraTopic
{
    Assigned,
    Mentioned,
    Status,
    Comments,
    Priority,
    Reassigned,
    Version,
    Content,
    Attachment,
    Other,
}

internal static class JiraTopics
{
    public static TopicList<JiraRole> Roles { get; } = new("roles", "哪些單",
        new(JiraRole.Assignee, "assignee", "指派給我的", IsOn: true),
        new(JiraRole.Reporter, "reporter", "我報告的", IsOn: true),
        new(JiraRole.Watcher, "watcher", "我關注的", IsOn: true));

    public static TopicList<JiraTopic> All { get; } = new("topics", "要通知的事",
        new(JiraTopic.Assigned, "assigned", "指派給我", IsOn: true),
        new(JiraTopic.Mentioned, "mentioned", "提到我", IsOn: true),
        new(JiraTopic.Comments, "comments", "留言", IsOn: true),
        new(JiraTopic.Status, "status", "狀態改變", IsOn: true),
        new(JiraTopic.Priority, "priority", "優先度、到期日改變", IsOn: true),
        new(JiraTopic.Reassigned, "reassigned", "改指派給別人", IsOn: false),
        new(JiraTopic.Version, "version", "修復版本、Sprint 改變", IsOn: false),
        new(JiraTopic.Content, "content", "標題、描述改變", IsOn: false),
        new(JiraTopic.Attachment, "attachment", "新的附件", IsOn: false),
        new(JiraTopic.Other, "other", "其他欄位改變", IsOn: false));

    /// <summary>「指派給我」和「提到我」不看「哪些單」，跟我無關的單也要通知。</summary>
    public static bool NeedsRole(JiraTopic topic) => topic is not (JiraTopic.Assigned or JiraTopic.Mentioned);

    /// <summary>主程式合併通知時用的名稱，例如「你不在時有 3 則留言」。</summary>
    public static NotificationKind KindOf(JiraTopic topic) => new("則", topic switch
    {
        JiraTopic.Assigned => "指派給你",
        JiraTopic.Mentioned => "提到你",
        JiraTopic.Comments => "留言",
        JiraTopic.Status => "狀態改變",
        _ => "單的改動",
    });
}
