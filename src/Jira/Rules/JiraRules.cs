using DeskNotifier.Plugins.Jira.Api;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>決定一件事要不要通知，標題用哪一種。不連網。</summary>
/// <param name="mention">留言裡提到我的寫法，例如 <c>[~ming]</c>。</param>
internal sealed class JiraRules(IReadOnlySet<JiraRole> roles, IReadOnlySet<JiraTopic> topics, JiraUser me, string mention)
{
    /// <returns>這件事裡有打開的那幾種，標題要用的在最前面。空的就是不用通知。</returns>
    public IReadOnlyList<JiraTopic> Decide(Issue issue, Happening what)
    {
        var isRelated = (roles.Contains(JiraRole.Assignee) && IsMe(issue.Assignee)) || (roles.Contains(JiraRole.Reporter) && IsMe(issue.Reporter))
            || (roles.Contains(JiraRole.Watcher) && issue.IsWatching);
        return [.. TopicsOf(issue, what).Distinct().Where(t => topics.Contains(t) && (isRelated || !JiraTopics.NeedsRole(t))).Order()];
    }

    public bool IsMe(JiraUser? user) => user is not null && user.Id == me.Id;

    private IEnumerable<JiraTopic> TopicsOf(Issue issue, Happening what)
    {
        if (what.IsCreation)
        {
            // 開單之後馬上又改指派的話，要看最前面那次是從誰改的，才知道開單時指派給誰
            var firstAssignee = issue.Changes.SelectMany(c => c.Fields).FirstOrDefault(f => f.Field == "assignee")?.From;
            if (firstAssignee is null ? IsMe(issue.Assignee) : Fields.IsMe(firstAssignee, me)) yield return JiraTopic.Assigned;
            if (Mentions(issue.Description)) yield return JiraTopic.Mentioned;
        }

        foreach (var change in what.Changes)
        {
            yield return Fields.TopicOf(change, me);
            if (change.Field == "description" && Mentions(change.ToText) && !Mentions(change.FromText)) yield return JiraTopic.Mentioned;
        }

        if (what.Comment is { } comment) yield return Mentions(comment.Body) ? JiraTopic.Mentioned : JiraTopic.Comments;
    }

    private bool Mentions(string text) => text.Contains(mention, StringComparison.OrdinalIgnoreCase);
}
