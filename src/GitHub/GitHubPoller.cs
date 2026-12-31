using System.Globalization;
using DeskNotifier.Plugins.GitHub.Api;
using DeskNotifier.Plugins.GitHub.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub;

/// <summary>查一輪：看收件匣有哪些新的，問清楚發生了什麼事，再看之前通知過的有沒有讀過。上一輪的位置全在進度裡。</summary>
internal sealed class GitHubPoller(GitHubSession session, GitHubSettings settings, Action<string> log)
{
    // 記在 Tracked.Detail：使用者在工具裡看過了，但是同一個 issue 或 PR 還有別則沒看，還不能在 GitHub 標成已讀
    private const string ReadHere = "read";

    private readonly IGitHubApi _api = session.Api;

    public async Task<PollResult> PollAsync(string? checkpoint, CancellationToken ct)
    {
        var previous = Progress.Parse(checkpoint, UserId(session.Me));
        if (previous is not null && session.IsTooSoon) return new PollResult(checkpoint!, []);

        // 要看得到之前通知過的每一筆，才知道哪些讀過了，所以從最舊的那一則開始要
        var start = previous?.LastAt ?? _api.ServerNow;
        var oldest = previous?.Unread.Select(u => u.At).Append(start).Min() ?? start;
        var inbox = await _api.GetUnreadAsync(Later(oldest - CommonLimits.Overlap, _api.ServerNow - CommonLimits.MaxAge), ct);
        session.WaitAtLeast(inbox.PollInterval);
        var now = _api.ServerNow;

        var seen = (previous?.Recent ?? []).ToHashSet();
        var fresh = inbox.Threads.Where(t => (previous is null || t.UpdatedAt >= start - CommonLimits.Overlap) && !seen.Contains(KeyOf(t))).ToList();
        if (previous is null) return new PollResult(new Progress(Progress.StampOf(UserId(session.Me)), now, [.. fresh.Select(KeyOf)], [], new Dictionary<string, long>()).Serialize(), []);

        var wanted = fresh.Where(t => !(settings.OnlyMine && t.Reason == "subscribed") && settings.Repos.Allows(t.FullName)).ToList();
        var subjects = await _api.GetSubjectsAsync([.. wanted.Where(t => t.IsIssueOrPullRequest)], ct);
        var classifier = new Classifier(session.Me, settings.Topics, seen);
        var lastSeen = LastSeen(previous.Recent);
        var (items, understood) = (new List<(NotificationItem Item, Tracked Tracked)>(), new List<string>());
        foreach (var thread in wanted)
        {
            var release = thread is { Type: "Release", Number: > 0 } && settings.Topics.Contains(GitHubTopic.Releases) ? await _api.GetReleaseAsync(thread.Owner, thread.Repo, thread.Number, ct) : null;

            // 收件匣可能晚幾分鐘才出現，所以從上一輪和這一筆的更新時間裡，比較早的那個開始看
            var since = (thread.UpdatedAt < start ? thread.UpdatedAt : start) - Limits.Slack;
            var (happenings, ids) = classifier.Understand(thread, subjects.GetValueOrDefault(thread.Id), release, since, Later(lastSeen.GetValueOrDefault(thread.Id), thread.LastReadAt ?? default));
            understood.AddRange(ids);
            items.AddRange(happenings.Select(h => (NotificationFactory.Create(_api.Server, h, Attachments.In(_api.Server, h.TextId), log), Track(h, thread))));
        }

        items = [.. items.OrderBy(i => i.Item.Time)];
        if (items.Count > CommonLimits.MaxItemsPerRound)
        {
            log($"一次有 {items.Count} 則，只通知最新的 {CommonLimits.MaxItemsPerRound} 則");
            items = [.. items.TakeLast(CommonLimits.MaxItemsPerRound)];
        }

        var read = previous.Unread.Where(u => IsRead(u, inbox)).Select(u => u.Id).ToHashSet();
        var progress = new Progress(
            previous.User, now, [.. previous.Recent.Except(understood), .. understood, .. fresh.Select(KeyOf)],
            [.. previous.Unread.Where(u => !read.Contains(u.Id) && u.At >= now - CommonLimits.MaxAge), .. items.Select(i => i.Tracked)], new Dictionary<string, long>());
        return new PollResult(progress.Serialize(), [.. items.Select(i => i.Item)]) { ReadElsewhere = [.. read] };
    }

    /// <summary>
    /// 使用者在工具標成已讀的，在 GitHub 也標。GitHub 一個 issue 或 PR 只有一筆，所以它的通知全部看過了才標。
    /// 標成未讀的只改這裡，GitHub 沒有標成未讀的 API。
    /// </summary>
    /// <returns>新的進度。</returns>
    public async Task<string> SyncReadAsync(string checkpoint, IReadOnlyList<ReadChange> changes, CancellationToken ct)
    {
        if (Progress.Parse(checkpoint, UserId(session.Me)) is not { } progress) return checkpoint;

        // 同一則以最後一次為準
        var latest = new Dictionary<string, bool>();
        foreach (var change in changes) latest[change.ItemId] = change.IsRead;

        var unread = progress.Unread.Select(u => latest.TryGetValue(u.Id, out var isRead) ? u with { Detail = isRead ? ReadHere : "" } : u).ToList();
        var lastSeen = LastSeen(progress.Recent);
        foreach (var thread in unread.GroupBy(u => u.Target).Where(g => g.All(u => u.Detail == ReadHere)).Select(g => g.Key).ToList())
        {
            if (await _api.MarkReadAsync(thread, lastSeen.GetValueOrDefault(thread, progress.LastAt), ct)) unread.RemoveAll(u => u.Target == thread);
        }

        return (progress with { Unread = unread }).Serialize();
    }

    private static string UserId(Me me) => me.Id.ToString(CultureInfo.InvariantCulture);

    // 同一筆有新動靜時更新時間會變，要再看一次
    private static string KeyOf(GitHubThread thread) => $"{thread.Id}@{thread.UpdatedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";

    // 每一筆上次看到的更新時間，從 KeyOf 存的讀回來
    private static Dictionary<string, DateTimeOffset> LastSeen(IReadOnlyList<string> recent)
    {
        var found = new Dictionary<string, DateTimeOffset>();
        foreach (var key in recent)
        {
            if (key.Split('@') is [var id, var at] && long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) found[id] = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        return found;
    }

    // 查到的事可能比收件匣那一筆的更新時間晚。記比較早的，下一輪才要得到同一筆
    private static Tracked Track(Happening what, GitHubThread thread) => new(what.Id, thread.Id, what.At < thread.UpdatedAt ? what.At : thread.UpdatedAt);

    private static bool IsRead(Tracked entry, Inbox inbox)
    {
        // 還在收件匣裡，但是讀過之後又有新動靜：讀到的時間以前的都算讀過
        if (inbox.Threads.FirstOrDefault(t => t.Id == entry.Target) is { } thread) return thread.LastReadAt >= entry.At;

        // 沒讀的太多沒有全部拿到時，比拿到的都舊的不能當成讀過
        return inbox.IsComplete || entry.At > inbox.Threads.Min(t => t.UpdatedAt);
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
