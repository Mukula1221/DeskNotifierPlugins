using System.Globalization;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>組出「最近更新、跟我有關的單」的 JQL。</summary>
internal static class JiraQuery
{
    /// <param name="age">多久以前到現在。寫成「幾分鐘前」，因為 Jira 照每個人設定的時區解讀日期。</param>
    /// <param name="word">用搜尋找提到我的留言時，要找的字。</param>
    /// <param name="canUseWatchers">管理員可以把關注功能關掉，那時候用到 watcher 會整個查不了。</param>
    /// <returns>什麼都不用找時是 null。</returns>
    public static string? Build(TimeSpan age, IReadOnlySet<JiraRole> roles, IReadOnlySet<JiraTopic> topics, string word, bool canUseWatchers)
    {
        var needsRole = topics.Any(JiraTopics.NeedsRole);
        var conditions = new List<string>();
        if (topics.Contains(JiraTopic.Assigned) || (needsRole && roles.Contains(JiraRole.Assignee))) conditions.Add("assignee = currentUser()");
        if (needsRole && roles.Contains(JiraRole.Reporter)) conditions.Add("reporter = currentUser()");
        if (needsRole && roles.Contains(JiraRole.Watcher) && canUseWatchers) conditions.Add("watcher = currentUser()");
        if (topics.Contains(JiraTopic.Mentioned) && word.Length > 0)
        {
            // 裡面再包一層引號是整句搜尋，帳號裡的小數點和底線才不會被拆成好幾個字
            var phrase = Escape($"\"{Escape(word)}\"");
            conditions.Add($"comment ~ \"{phrase}\"");
            conditions.Add($"description ~ \"{phrase}\"");
        }

        return conditions.Count == 0 ? null : string.Create(CultureInfo.InvariantCulture,
            $"updated >= -{Math.Max(1, (long)Math.Ceiling(age.TotalMinutes))}m AND ({string.Join(" OR ", conditions)}) ORDER BY updated DESC");
    }

    private static string Escape(string text) => text.Replace(@"\", @"\\").Replace("\"", "\\\"");
}
