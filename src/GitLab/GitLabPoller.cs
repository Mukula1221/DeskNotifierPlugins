using System.Globalization;
using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.GitLab.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab;

/// <summary>查一輪：找出上次之後發生的事，決定哪些要通知，再看之前通知過的有沒有讀過。上一輪的位置全在進度裡。</summary>
internal sealed class GitLabPoller(GitLabSession session, GitLabSettings settings, Action<string> log)
{
    private readonly IGitLabApi _api = session.Api;
    private readonly Person _me = session.Me;

    // 同一輪裡同一張單常有好幾則留言，只問一次
    private readonly Dictionary<ItemRef, Item?> _items = [];

    public async Task<PollResult> PollAsync(string? checkpoint, CancellationToken ct)
    {
        var previous = Progress.Parse(checkpoint, UserId(_me));
        var todos = await _api.GetPendingTodosAsync(ct);

        // 先記下現在幾點再查動態，查的期間發生的事留給下一輪
        var now = _api.ServerNow;
        var since = Later((previous?.LastAt ?? now) - CommonLimits.Overlap, now - CommonLimits.MaxAge);
        var seen = (previous?.Recent ?? []).ToHashSet();
        var memory = new Memory(previous?.Numbers, now);

        var newTodos = todos.Items.Where(t => t.At >= since && !seen.Contains(KeyOf(t))).OrderBy(t => t.At).ThenBy(t => t.Id).ToList();
        var activities = settings.WantsActivities ? await FindActivitiesAsync(since, seen, canCatchUp: previous is not null, ct) : [];
        var processed = newTodos.Select(KeyOf).Concat(activities.Select(a => a.Key));
        if (previous is null) return new PollResult(new Progress(Progress.StampOf(UserId(_me)), now, [.. processed], [], memory.Numbers).Serialize(), []);

        var mine = activities.Where(a => a.Author.Id == _me.Id).ToList();
        foreach (var push in mine.Where(a => a.Kind is ActivityKind.Pushed or ActivityKind.Merged)) memory.Remember($"pushed:{push.ProjectId}", push.At);

        // 待辦放前面：同一件事兩邊都有時留待辦的，待辦完成後才知道要標成已讀
        var happenings = newTodos.Select(t => Happening.From(t, _me)).OfType<Happening>().ToList();
        foreach (var activity in activities.Where(a => a.Author.Id != _me.Id))
        {
            if (await UnderstandAsync(activity, ct) is { } happening) happenings.Add(happening);
        }

        // 先拿掉使用者關掉的再合併。合併會兩件留一件，留到關掉的那件就兩件都不會跳
        happenings = MergeSameAction([.. happenings.Where(h => seen.Contains(h.Id) || settings.Topics.Contains(h.Topic))]);
        happenings.AddRange(await FindPipelinesAsync(memory, now, seen, ct));

        var items = new List<(NotificationItem Item, Tracked Tracked)>();
        var links = new Dictionary<string, long>();
        foreach (var what in happenings.DistinctBy(h => h.Id).OrderBy(h => h.At))
        {
            if (seen.Contains(what.Id))
            {
                // 上一輪從動態通知過，這一輪待辦才出現。不再通知，只記下是哪一個待辦
                if (what.TodoId > 0) links[what.Id] = what.TodoId;
                continue;
            }

            // 已經自己回覆或處理過了
            if (what.Item is not null && mine.Any(a => a.Item == what.Item && a.At > what.At)) continue;
            if (what.Verb == Verb.PipelineFailed && !memory.IsFirstFailure(what)) continue;
            if (await FindWantedAsync(what, ct) is not { } wanted) continue;
            items.Add((NotificationFactory.Create(_api.Server, wanted.Project, what, Uploads.In(_api.Server, wanted.Project), log), new Tracked(what.Id, what.Item?.Key ?? "", what.At, what.TodoId > 0 ? $"{what.TodoId}" : "")));
        }

        if (items.Count > CommonLimits.MaxItemsPerRound)
        {
            log($"一次有 {items.Count} 則，只通知最新的 {CommonLimits.MaxItemsPerRound} 則");
            items = [.. items.TakeLast(CommonLimits.MaxItemsPerRound)];
        }

        var tracked = previous.Unread.Select(u => links.TryGetValue(u.Id, out var todoId) ? u with { Detail = $"{todoId}" } : u).Where(u => u.At >= now - CommonLimits.MaxAge).ToList();
        var read = tracked.Where(u => IsRead(u, todos, mine)).Select(u => u.Id).ToHashSet();
        var progress = new Progress(
            previous.User, now,
            [.. previous.Recent, .. processed, .. happenings.Select(h => h.Id).Where(id => !seen.Contains(id))],
            [.. tracked.Where(u => !read.Contains(u.Id)), .. items.Select(i => i.Tracked)],
            memory.Numbers);
        return new PollResult(progress.Serialize(), [.. items.Select(i => i.Item)]) { ReadElsewhere = [.. read] };
    }

    /// <summary>使用者在工具標成已讀的，把 GitLab 的待辦標成完成。標成未讀的不動，GitLab 沒有把待辦放回來的 API。</summary>
    /// <returns>新的進度。</returns>
    public async Task<string> SyncReadAsync(string checkpoint, IReadOnlyList<ReadChange> changes, CancellationToken ct)
    {
        if (Progress.Parse(checkpoint, UserId(_me)) is not { } progress) return checkpoint;

        // 同一則以最後一次為準
        var latest = new Dictionary<string, bool>();
        foreach (var change in changes) latest[change.ItemId] = change.IsRead;

        var unread = progress.Unread.ToList();
        foreach (var entry in progress.Unread.Where(u => u.Detail.Length > 0 && latest.GetValueOrDefault(u.Id)))
        {
            await _api.MarkDoneAsync(long.Parse(entry.Detail, CultureInfo.InvariantCulture), ct);
            unread.Remove(entry);
        }

        return (progress with { Unread = unread }).Serialize();
    }

    internal static string UserId(Person me) => me.Id.ToString(CultureInfo.InvariantCulture);

    private static string KeyOf(Todo todo) => $"t{todo.Id}";

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    // 沒處理過的動態，舊的在前
    private async Task<IReadOnlyList<Activity>> FindActivitiesAsync(DateTimeOffset since, HashSet<string> seen, bool canCatchUp, CancellationToken ct)
    {
        var latest = await _api.GetLatestActivitiesAsync(ct);

        // GitLab 固定只給最新 20 筆。全部都是新的，表示中間可能有漏，才要逐個專案補
        if (canCatchUp && latest.Count > 0 && !latest.Any(a => a.At < since || seen.Contains(a.Key)))
            latest = [.. latest, .. await CatchUpAsync(since, ct)];

        // GitLab 給的是新的在前。先整個反過來，同一秒的好幾件事順序才會對
        return [.. latest.Where(a => a.At >= since && !seen.Contains(a.Key)).DistinctBy(a => a.Key).Reverse().OrderBy(a => a.At)];
    }

    private async Task<List<Activity>> CatchUpAsync(DateTimeOffset since, CancellationToken ct)
    {
        // GitLab 記的「最近有動靜」最多會慢 1 小時才更新
        var projects = await _api.GetProjectsAsync(since.AddHours(-1), Limits.CatchUpProjects + 1, ct);
        if (projects.Count > Limits.CatchUpProjects) log($"這段時間有動靜的專案太多，只補最近的 {Limits.CatchUpProjects} 個");

        var found = new List<Activity>();
        foreach (var project in projects.Take(Limits.CatchUpProjects).Where(p => settings.Projects.Allows(p.Path)))
        {
            if (await _api.GetProjectActivitiesAsync(project.Id, since, ct) is { } activities) found.AddRange(activities);
            else log($"專案 {project.Id} 的動態查不出來，這次跳過");
        }

        return found;
    }

    private async Task<Happening?> UnderstandAsync(Activity activity, CancellationToken ct)
    {
        if (activity.Kind == ActivityKind.Pushed)
        {
            // 每一次推都要多問一次 GitLab，沒打開就不問
            if (!settings.Topics.Contains(GitLabTopic.MergeRequestPushed)) return null;
            return await _api.FindMergeRequestAsync(activity.ProjectId, activity.Branch, ct) is not { } pushed ? null : new Happening($"event-{activity.Key}", Verb.Push, activity.At)
            {
                Author = activity.Author, ProjectId = activity.ProjectId, Item = pushed.Ref, Subject = pushed.Title, Participates = pushed.IsSubscribed,
            };
        }

        var happening = Happening.From(activity, _me);
        if (happening is not { Verb: Verb.Open }) return happening;

        // GitLab 的動態把「開新的」和「重新打開」都寫成 opened，看那張單什麼時候開的才知道
        var item = await GetItemAsync(activity.Item!, ct);
        var isNew = item is null || (activity.At - item.CreatedAt).Duration() < Limits.SameAction;
        return isNew ? happening with { Text = item?.Description ?? "" } : happening with { Verb = Verb.Reopen };
    }

    // 同一個人在同一張單上做一件事，GitLab 會同時產生待辦和動態
    private static List<Happening> MergeSameAction(List<Happening> happenings)
    {
        var result = happenings.ToList();
        foreach (var todo in happenings.Where(h => h.TodoId > 0 && h.Item is not null))
        {
            var same = result.Where(h => h.TodoId == 0 && h.Item == todo.Item && h.Author?.Id == todo.Author?.Id && (h.At - todo.At).Duration() <= Limits.SameAction).ToList();

            // 開 MR 的同時請你 review：只說請你 review
            result.RemoveAll(h => h.Verb == Verb.Open && same.Contains(h));

            if (todo.Verb is not (Verb.Review or Verb.Approve)) continue;
            if (same.Find(h => h.Verb == Verb.Approve) is { } approved)
            {
                result.Remove(approved);
                result[result.IndexOf(todo)] = todo with { Verb = Verb.Approve };
            }
            else if (todo.Verb == Verb.Review && same.Exists(h => h.Verb is Verb.Comment or Verb.Mention))
            {
                // 審查時留的言會各跳一則，不用再說一次「審查了」
                result.Remove(todo);
            }
        }

        return result;
    }

    private async Task<List<Happening>> FindPipelinesAsync(Memory memory, DateTimeOffset now, HashSet<string> seen, CancellationToken ct)
    {
        var found = new List<Happening>();
        if (!settings.WantsPipelines) return found;

        foreach (var projectId in memory.RecentlyPushed)
        {
            // 查不出來的專案下一輪從同一個時間再查，恢復之後才不會漏
            if (await _api.GetPipelinesAsync(projectId, _me.Username, memory.PipelinesSince(projectId), ct) is not { } pipelines) continue;
            memory.Remember($"checked:{projectId}", now);
            foreach (var pipeline in pipelines.Where(p => p.Status is "failed" or "success").Reverse())
            {
                var id = $"pipeline-{pipeline.Id}-{pipeline.Status}";
                if (seen.Contains(id)) continue;

                var verb = pipeline.Status == "failed" ? Verb.PipelineFailed
                    : seen.Contains($"pipeline-{pipeline.Id}-failed") || await _api.GetPreviousStatusAsync(pipeline, ct) == "failed" ? Verb.PipelineFixed
                    : Verb.PipelineSucceeded;
                found.Add(new Happening(id, verb, pipeline.UpdatedAt) { ProjectId = projectId, PipelineId = pipeline.Id, Subject = $"分支 {pipeline.Branch}", Branch = pipeline.Branch, Participates = true });
            }
        }

        return found;
    }

    /// <summary>三個條件都符合才通知：要通知的事、專案、通知範圍。便宜的先看，最後才問 GitLab。</summary>
    /// <returns>要通知時是它的專案，不屬於專案的 Project 是 null。不通知時是 null。</returns>
    private async Task<Wanted?> FindWantedAsync(Happening what, CancellationToken ct)
    {
        if (!settings.Topics.Contains(what.Topic)) return null;
        if (what.ProjectId == 0) return settings.Projects.Allows("") ? new Wanted(null) : null;

        var project = await session.GetProjectAsync(what.ProjectId, ct);
        if (project is null || !settings.Projects.Allows(project.Path)) return null;

        var level = settings.Scope switch
        {
            Scope.Mine => EffectiveLevel.Participate,
            Scope.All => EffectiveLevel.Watch,
            _ => await session.GetLevelAsync(project, ct),
        };
        if (level.Allows(what.Topic, what.GitLabEvent, what.Participates)) return new Wanted(project);

        // 參與了就會通知的，才值得多問一次有沒有參與。commit 這類沒有編號的東西問不到
        return !what.Participates && what.Item is { } item && level.Allows(what.Topic, what.GitLabEvent, participates: true)
            && await GetItemAsync(item, ct) is { IsSubscribed: true } ? new Wanted(project) : null;
    }

    private async Task<Item?> GetItemAsync(ItemRef item, CancellationToken ct)
    {
        if (!_items.TryGetValue(item, out var known)) _items[item] = known = await _api.GetItemAsync(item, ct);
        return known;
    }

    private static bool IsRead(Tracked entry, TodoList todos, List<Activity> mine)
    {
        if (entry.Target.Length > 0 && mine.Any(a => a.Item?.Key == entry.Target && a.At >= entry.At)) return true;
        if (!long.TryParse(entry.Detail, NumberStyles.None, CultureInfo.InvariantCulture, out var todoId) || todos.Items.Any(t => t.Id == todoId)) return false;

        // 待辦太多沒有全部讀到時，比讀到的都舊的不能當成已經完成
        return todos.IsComplete || todoId > todos.Items.Min(t => t.Id);
    }

    private sealed record Wanted(Project? Project);

    /// <summary>進度裡的數字：最近推過哪些專案、那些專案的 pipeline 查到什麼時候，和哪些分支的 pipeline 剛失敗過。</summary>
    private sealed class Memory
    {
        private readonly Dictionary<string, long> _numbers = [];

        public Memory(IReadOnlyDictionary<string, long>? saved, DateTimeOffset now)
        {
            foreach (var (key, value) in saved ?? new Dictionary<string, long>())
            {
                var keep = key.StartsWith("failed:", StringComparison.Ordinal) ? Limits.SamePipeline * 2 : Limits.PipelineLookback;
                if (DateTimeOffset.FromUnixTimeSeconds(value) >= now - keep) _numbers[key] = value;
            }
        }

        public IReadOnlyDictionary<string, long> Numbers => _numbers;

        public IEnumerable<long> RecentlyPushed => _numbers.Keys
            .Where(k => k.StartsWith("pushed:", StringComparison.Ordinal))
            .Select(k => long.Parse(k["pushed:".Length..], CultureInfo.InvariantCulture)).ToList();

        // 第一次查從推上去的時候開始，之後從上次查到的時間開始
        public DateTimeOffset PipelinesSince(long projectId) => _numbers.TryGetValue($"checked:{projectId}", out var last)
            ? DateTimeOffset.FromUnixTimeSeconds(last) - CommonLimits.Overlap
            : DateTimeOffset.FromUnixTimeSeconds(_numbers[$"pushed:{projectId}"]) - Limits.SameAction;

        public void Remember(string key, DateTimeOffset at) => _numbers[key] = Math.Max(_numbers.GetValueOrDefault(key), at.ToUnixTimeSeconds());

        // MR 的 pipeline 失敗，待辦和 pipeline 清單會各出現一次，先後不一定。只有分支名稱對得起來
        public bool IsFirstFailure(Happening what)
        {
            var key = $"failed:{what.ProjectId}:{Progress.StampOf(what.Branch)}";
            var isRepeated = _numbers.TryGetValue(key, out var last) && (what.At - DateTimeOffset.FromUnixTimeSeconds(last)).Duration() < Limits.SamePipeline;
            Remember(key, what.At);
            return !isRepeated;
        }
    }
}
