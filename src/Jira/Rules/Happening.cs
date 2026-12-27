using DeskNotifier.Plugins.Jira.Api;

namespace DeskNotifier.Plugins.Jira.Rules;

/// <summary>某個人對一張單做的一件事：開單、改了一些欄位、留言，或改欄位時順便留言。</summary>
/// <param name="Id">通知的識別碼，用第一筆異動或留言的編號。</param>
/// <param name="Changes">改了哪些欄位，照改的順序。同一個欄位改了好幾次時，只留最前和最後的值。</param>
internal sealed record Happening(string Id, JiraUser? Author, DateTimeOffset At, bool IsCreation, IReadOnlyList<FieldChange> Changes, Comment? Comment)
{
    /// <summary>一張單在 <paramref name="since"/> 之後的每一筆紀錄的編號，記在進度裡擋掉重複的。</summary>
    public static IEnumerable<string> KeysOf(Issue issue, DateTimeOffset since) =>
    [
        .. issue.CreatedAt >= since ? [KeyOf(issue)] : Array.Empty<string>(),
        .. issue.Changes.Where(c => c.At >= since).Select(KeyOf),
        .. issue.Comments.Where(c => c.At >= since).Select(KeyOf),
    ];

    /// <summary>找出 <paramref name="since"/> 之後、還沒處理過的事，舊的在前。同一個人的改動合成一件。</summary>
    public static IReadOnlyList<Happening> Find(Issue issue, DateTimeOffset since, IReadOnlySet<string> seen)
    {
        var found = new List<Happening>();
        if (issue.CreatedAt >= since && !seen.Contains(KeyOf(issue))) found.Add(new Happening(KeyOf(issue), issue.Creator ?? issue.Reporter, issue.CreatedAt, IsCreation: true, [], null));

        var comments = issue.Comments.Where(c => c.At >= since && !seen.Contains(KeyOf(c))).ToList();
        foreach (var byOne in issue.Changes.Where(c => c.At >= since && !seen.Contains(KeyOf(c))).GroupBy(c => c.Author?.Id ?? ""))
        {
            var changes = Combine(byOne.SelectMany(c => c.Fields));
            if (changes.Count == 0) continue;

            // 改狀態的視窗可以順便留言，Jira 分成兩筆紀錄，時間幾乎一樣
            var together = comments.Find(c => (c.Author?.Id ?? "") == byOne.Key && byOne.Any(b => (b.At - c.At).Duration() <= Limits.SameAction));
            if (together is not null) comments.Remove(together);
            var first = byOne.First();
            found.Add(new Happening(KeyOf(first), first.Author, byOne.Max(b => b.At), IsCreation: false, changes, together));
        }

        found.AddRange(comments.Select(c => new Happening(KeyOf(c), c.Author, c.At, IsCreation: false, [], c)));
        return [.. found.OrderBy(h => h.At)];
    }

    private static string KeyOf(Issue issue) => $"i{issue.Id}";

    private static string KeyOf(Change change) => $"c{change.Id}";

    private static string KeyOf(Comment comment) => $"m{comment.Id}";

    // 同一個欄位改了好幾次，只看最前和最後。改來改去又變回原樣的，等於沒改
    private static List<FieldChange> Combine(IEnumerable<FieldChange> changes)
    {
        var result = new List<FieldChange>();
        foreach (var change in changes.Where(c => !Fields.IsIgnored(c)))
        {
            var at = Fields.HasManyValues(change) ? -1 : result.FindIndex(r => r.Field == change.Field);
            if (at < 0) result.Add(change);
            else result[at] = result[at] with { To = change.To, ToText = change.ToText };
        }

        return [.. result.Where(c => c.From != c.To || c.FromText != c.ToText)];
    }
}
