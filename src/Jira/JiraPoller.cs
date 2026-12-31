using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.Plugins.Jira.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira;

/// <summary>查一輪：用 JQL 找最近更新、跟我有關的單，再從留言和異動紀錄看發生了什麼事。上一輪的位置全在進度裡。</summary>
internal sealed class JiraPoller(JiraSession session, JiraSettings settings, Action<string> log)
{
    private readonly IJiraApi _api = session.Api;
    private readonly JiraRules _rules = new(settings.Roles, settings.Topics, session.Me, session.Api.MentionOf(session.Me));

    public async Task<PollResult> PollAsync(string? checkpoint, CancellationToken ct)
    {
        var previous = Progress.Parse(checkpoint, session.Me.Id);
        var now = _api.ServerNow;
        var since = Later((previous?.LastAt ?? now) - CommonLimits.Overlap, now - CommonLimits.MaxAge);
        var seen = (previous?.Recent ?? []).ToHashSet();
        session.Forget(since);

        var processed = new List<string>();
        var read = new HashSet<string>();
        var items = new List<(NotificationItem Item, Tracked Tracked)>();
        foreach (var stamp in await FindUpdatedAsync(now - since, ct))
        {
            if (session.IsUnchanged(stamp)) continue;
            var issue = await _api.GetIssueAsync(stamp.Id, ct);
            session.Remember(stamp, now);
            if (issue is null)
            {
                log($"單 {stamp.Id} 的內容查不到，這次跳過");
                continue;
            }

            processed.AddRange(Happening.KeysOf(issue, since).Where(k => !seen.Contains(k)));

            // 第一次只記住位置。這幾分鐘發生的也記下來，下一輪才不會當成新的
            if (previous is null) continue;
            var happenings = Happening.Find(issue, since, seen);

            // 自己在這張單做過事，就是已經看過更早的了
            var mineAt = happenings.LastOrDefault(h => _rules.IsMe(h.Author))?.At ?? DateTimeOffset.MinValue;
            read.UnionWith(previous.Unread.Where(u => u.Target == issue.Id && u.At <= mineAt).Select(u => u.Id));
            foreach (var what in happenings.Where(h => !_rules.IsMe(h.Author) && h.At > mineAt))
            {
                var topics = _rules.Decide(issue, what);
                if (topics.Count == 0) continue;
                items.Add((NotificationFactory.Create(issue, what, topics, session.Me, comment => _api.AddressOf(issue.Key, comment), new Attachments(issue, _api.Server), log), new Tracked(what.Id, issue.Id, what.At)));
            }
        }

        items = [.. items.OrderBy(i => i.Item.Time)];
        if (items.Count > CommonLimits.MaxItemsPerRound)
        {
            log($"一次有 {items.Count} 則，只通知最新的 {CommonLimits.MaxItemsPerRound} 則");
            items = [.. items.TakeLast(CommonLimits.MaxItemsPerRound)];
        }

        var progress = new Progress(
            Progress.StampOf(session.Me.Id), now, [.. previous?.Recent ?? [], .. processed],
            [.. (previous?.Unread ?? []).Where(u => !read.Contains(u.Id) && u.At >= now - CommonLimits.MaxAge), .. items.Select(i => i.Tracked)],
            new Dictionary<string, long>());
        return new PollResult(progress.Serialize(), [.. items.Select(i => i.Item)]) { ReadElsewhere = [.. read] };
    }

    // 舊的在前，所以通知的順序和發生的順序一樣
    private async Task<IReadOnlyList<IssueStamp>> FindUpdatedAsync(TimeSpan age, CancellationToken ct)
    {
        while (JiraQuery.Build(age, settings.Roles, settings.Topics, _api.SearchWord(session.Me), session.CanUseWatchers) is { } jql)
        {
            // 多要一張才知道有沒有超過
            if (await _api.FindUpdatedAsync(jql, Limits.MaxIssuesPerRound + 1, ct) is { } found)
            {
                if (found.Count > Limits.MaxIssuesPerRound) log($"更新過的單太多，只看最近的 {Limits.MaxIssuesPerRound} 張");
                return [.. found.Take(Limits.MaxIssuesPerRound).Where(s => settings.Projects.Allows(ProjectOf(s.Key))).Reverse()];
            }

            if (!session.CanUseWatchers) throw new InvalidDataException("Jira 看不懂查詢條件（HTTP 400）");
            session.CanUseWatchers = false;
            log("這台 Jira 不能用「我關注的」找單，改用其他條件");
        }

        return [];
    }

    private static string ProjectOf(string key) => key.LastIndexOf('-') is > 0 and var at ? key[..at] : key;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
