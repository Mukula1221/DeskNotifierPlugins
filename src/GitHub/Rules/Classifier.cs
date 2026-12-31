using System.Globalization;
using System.Text.RegularExpressions;
using DeskNotifier.Plugins.GitHub.Api;

namespace DeskNotifier.Plugins.GitHub.Rules;

/// <param name="Happenings">要通知的每一件事，舊的在前。都是自己做的、只跟別人有關，或使用者關掉的，是空的。</param>
/// <param name="Seen">看過的每一件事，包含不用通知的。下一輪要交給 <see cref="Classifier"/>。</param>
internal sealed record Understood(IReadOnlyList<Happening> Happenings, IReadOnlyList<string> Seen);

/// <summary>
/// 看懂收件匣的一筆代表什麼事，寫成標題（設計「通知的寫法」）。不連網。
/// 收件匣的原因不能直接當成發生的事：被請過 review 的 PR，之後別人留言，原因還是 <c>review_requested</c>。
/// </summary>
/// <param name="topics">使用者打開的那幾種。</param>
/// <param name="seen">之前看過的每一件事。</param>
internal sealed partial class Classifier(Me me, IReadOnlySet<GitHubTopic> topics, IReadOnlySet<string> seen)
{
    private const string OpenedId = "open";

    /// <param name="subject">issue 或 PR 上最近發生的事。沒有權限看時是 null。</param>
    /// <param name="since">從什麼時候開始看。</param>
    /// <param name="handled">這一筆上次看到或讀過的時間，到這時候為止的事都處理過了。</param>
    public Understood Understand(GitHubThread thread, Subject? subject, Release? release, DateTimeOffset since, DateTimeOffset handled)
    {
        // 收件匣的原因不會變：請我 review 之後，每次有人留言都還是同一個原因。所以同一個原因只說一次
        var reasonId = IdOf(thread, thread.Reason);
        if (subject is null || !thread.IsIssueOrPullRequest)
        {
            var isFirst = !seen.Contains(reasonId);
            var what = thread.IsIssueOrPullRequest ? ByReason(thread, isFirst) : NotAnIssue(thread, isFirst, release);
            return new Understood(IsWanted(what) ? [what] : [], [reasonId]);
        }

        bool IsRecent(string id, DateTimeOffset at) => at >= since && at > handled && !seen.Contains(IdOf(thread, id));
        var events = subject.Events.Where(e => e.Kind != EventKind.Commit).ToList();
        var commits = subject.Events.Where(e => e.Kind == EventKind.Commit).ToList();
        var recent = events.Where(e => IsRecent(e.Id, e.At)).ToList();
        var isNew = IsRecent(OpenedId, subject.CreatedAt);

        // commit 寫好放幾天才推，從時間看不出來。上次看過這個 PR 的 commit 的話，沒看過的就是後來推的
        var isCompared = commits.Exists(c => seen.Contains(IdOf(thread, c.Id)));
        var pushed = isNew ? [] : commits.Where(c => isCompared ? !seen.Contains(IdOf(thread, c.Id)) : IsRecent(c.Id, c.At)).ToList();

        var others = recent.Where(e => !IsMe(e.Actor) && !IsPartOfMerge(events, e)).ToList();
        var ask = FindAsk(thread, others);
        var found = others.Where(e => e.Kind != EventKind.AskReview || e.Id == ask?.Id).Select(e => FromEvent(thread, subject, e)).OfType<Happening>().ToList();
        found.AddRange(pushed.Where(c => !IsMe(c.Actor)).GroupBy(c => c.Actor).Select(g => FromCommits(thread, subject, [.. g])));

        // 開 PR 的同時請我 review，只說請我 review
        if (isNew && !IsMe(subject.Author) && !found.Exists(h => IsWanted(h) && h.Topic is GitHubTopic.Review or GitHubTopic.Assigned && (h.At - subject.CreatedAt).Duration() <= Limits.SameAction))
            found.Add(Opened(thread, subject));

        // 這段時間的事都處理過的話，是 GitHub 又更新了一次，不用再說
        if (pushed.Count == 0 && subject.CreatedAt < since && events.TrueForAll(e => e.At < since)) found.Add(Unexplained(thread, subject, mayBePush: commits.Count > 0 && !isCompared));

        return new Understood(
            [.. found.Where(IsWanted).OrderBy(h => h.At)],
            [reasonId, .. recent.Concat(commits).Select(e => IdOf(thread, e.Id)), .. isNew ? [IdOf(thread, OpenedId)] : Array.Empty<string>()]);
    }

    // 一次請好幾個團隊時，GitHub 每個團隊各記一筆，只說一次。有直接請我的就說那一筆。
    // 看不出是不是我的團隊，收件匣的原因是 review_requested 才算有請到我
    private TimelineEvent? FindAsk(GitHubThread thread, List<TimelineEvent> others)
    {
        var asks = others.Where(e => e.Kind == EventKind.AskReview && (e.IsTeam ? thread.Reason == "review_requested" : IsMe(e.Target))).ToList();
        return asks.Find(e => !e.IsTeam) ?? asks.LastOrDefault();
    }

    // 合併時 GitHub 會同時記一筆關閉
    private static bool IsPartOfMerge(List<TimelineEvent> events, TimelineEvent e) =>
        e.Kind == EventKind.Close && events.Exists(m => m.Kind == EventKind.Merge && (m.At - e.At).Duration() <= Limits.SameAction);

    private static string Who(string login) => login.Length > 0 ? login : "有人";

    private static string Where(GitHubThread thread) => $"{thread.Repo}#{thread.Number.ToString(CultureInfo.InvariantCulture)}";

    private static string RepoPath(GitHubThread thread) => $"/{Uri.EscapeDataString(thread.Owner)}/{Uri.EscapeDataString(thread.Repo)}";

    private static string ItemPath(GitHubThread thread) =>
        $"{RepoPath(thread)}/{(thread.Type == "PullRequest" ? "pull" : "issues")}/{thread.Number.ToString(CultureInfo.InvariantCulture)}";

    private static string IdOf(GitHubThread thread, string eventId) => $"{thread.Id}:{eventId}";

    // 查不到發生什麼事時，同一筆每次更新算一件
    private static string IdOf(GitHubThread thread) => IdOf(thread, thread.UpdatedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

    private bool IsMe(string login) => string.Equals(login, me.Login, StringComparison.OrdinalIgnoreCase);

    private bool IsWanted(Happening what) => GitHubTopics.Allows(topics, what.Topic);

    private Happening? FromEvent(GitHubThread thread, Subject subject, TimelineEvent e)
    {
        var (who, where, isPullRequest) = (Who(e.Actor), Where(thread), thread.Type == "PullRequest");
        var stateTopic = isPullRequest ? GitHubTopic.PullRequestState : GitHubTopic.IssueState;
        (GitHubTopic Topic, string Title)? what = e.Kind switch
        {
            EventKind.Approve => (GitHubTopic.Reviewed, $"{who} 核准 {where}"),
            EventKind.RequestChanges => (GitHubTopic.Reviewed, $"{who} 要求修改 {where}"),
            EventKind.Comment or EventKind.Review when TextTools.Mentions(e.Body, me.Login) => (GitHubTopic.Mentioned, $"{who} 在 {where} 提到你"),
            EventKind.Comment or EventKind.Review when thread.Reason == "team_mention" && e.Body.Contains($"@{thread.Owner}/", StringComparison.OrdinalIgnoreCase)
                => (GitHubTopic.TeamMentioned, $"{who} 在 {where} 提到你的團隊"),
            EventKind.Comment or EventKind.Review => (GitHubTopic.Comments, $"{who} 在 {where} 留言"),
            EventKind.AskReview => (GitHubTopic.Review, $"{who} 請你{(e.IsTeam ? "的團隊" : "")} review {where}"),
            EventKind.Assign => IsMe(e.Target) ? (GitHubTopic.Assigned, $"{who} 把 {where} 指派給你") : null,
            EventKind.Merge => (stateTopic, $"{who} 合併 {where}"),
            EventKind.Close => (stateTopic, $"{who} 關閉 {where}"),
            EventKind.Reopen => (stateTopic, $"{who} 重新打開 {where}"),
            _ => null,
        };
        if (what is not { } found) return null;

        var (textId, text) = e.Kind is EventKind.AskReview or EventKind.Assign ? (subject.Id, subject.Body) : (e.BodyId, e.Body);
        return new Happening(IdOf(thread, e.Id), found.Topic, found.Title, e.At, PathOf(thread, e.Address)) { Subject = subject.Title, Text = text, TextId = textId };
    }

    private static Happening FromCommits(GitHubThread thread, Subject subject, IReadOnlyList<TimelineEvent> commits) =>
        new(IdOf(thread, commits[^1].Id), GitHubTopic.PullRequestPushed, $"{Who(commits[0].Actor)} 推了 {commits.Count} 個 commit 到 {Where(thread)}", thread.UpdatedAt, ItemPath(thread))
        {
            Subject = subject.Title, Text = commits[^1].Body,
        };

    private Happening Opened(GitHubThread thread, Subject subject)
    {
        var (topic, title) = TextTools.Mentions(subject.Body, me.Login) ? (GitHubTopic.Mentioned, $"{Who(subject.Author)} 在 {Where(thread)} 提到你")
            : (thread.Type == "PullRequest" ? GitHubTopic.NewPullRequest : GitHubTopic.NewIssue, $"{Who(subject.Author)} 開了 {Where(thread)}");
        return new Happening(IdOf(thread, OpenedId), topic, title, subject.CreatedAt, ItemPath(thread)) { Subject = subject.Title, Text = subject.Body, TextId = subject.Id };
    }

    // 第一次看到這個 PR 時，不知道哪些 commit 是剛推的。時間軸上沒有別的事，多半就是推了 commit
    private static Happening Unexplained(GitHubThread thread, Subject subject, bool mayBePush) =>
        new(IdOf(thread), mayBePush ? GitHubTopic.PullRequestPushed : GitHubTopic.Unknown, $"{Where(thread)} {(mayBePush ? "有新的 commit" : "有新動靜")}", thread.UpdatedAt, ItemPath(thread)) { Subject = subject.Title };

    private static Happening ByReason(GitHubThread thread, bool isFirst)
    {
        var where = Where(thread);
        var (topic, title) = (isFirst ? thread.Reason : "") switch
        {
            "review_requested" => (GitHubTopic.Review, $"有人請你 review {where}"),
            "assign" => (GitHubTopic.Assigned, $"有人把 {where} 指派給你"),
            "mention" => (GitHubTopic.Mentioned, $"有人在 {where} 提到你"),
            "team_mention" => (GitHubTopic.TeamMentioned, $"有人在 {where} 提到你的團隊"),
            _ => (GitHubTopic.Unknown, $"{where} 有新動靜"),
        };
        return new Happening(IdOf(thread), topic, title, thread.UpdatedAt, ItemPath(thread)) { Subject = thread.Title };
    }

    private static Happening NotAnIssue(GitHubThread thread, bool isFirst, Release? release)
    {
        var (repo, path, isMention) = (thread.Repo, RepoPath(thread), isFirst && thread.Reason == "mention");
        Happening Make(GitHubTopic topic, string title, string page = "", string subject = "", string text = "") => new(IdOf(thread), topic, title, thread.UpdatedAt, path + page) { Subject = subject, Text = text };

        switch (thread.Type)
        {
            case "Release":
                return release is { Tag.Length: > 0 }
                    ? Make(GitHubTopic.Releases, $"{repo} 發布 {release.Tag}", $"/releases/tag/{Uri.EscapeDataString(release.Tag)}", release.Name.Length > 0 ? release.Name : thread.Title, release.Body)
                    : Make(GitHubTopic.Releases, $"{repo} 發布新版本", "/releases", thread.Title);
            case "CheckSuite" or "WorkflowRun" when DeployRequest().Match(thread.Title) is { Success: true } deploy:
                return Make(GitHubTopic.Review, $"{deploy.Groups[1].Value} 請你核准 {repo} 的部署", "/actions");
            case "CheckSuite" or "WorkflowRun" when thread.Reason == "approval_requested":
                return Make(GitHubTopic.Review, $"有人請你核准 {repo} 的部署", "/actions", thread.Title);
            case "CheckSuite" or "WorkflowRun":
                return ActionsResult(thread, Make);
            case "Discussion":
                return Make(isMention ? GitHubTopic.Mentioned : GitHubTopic.Discussions, isMention ? $"有人在 {repo} 的討論提到你" : $"{repo} 的討論有新動靜",
                    thread.Number > 0 ? $"/discussions/{thread.Number.ToString(CultureInfo.InvariantCulture)}" : "/discussions", thread.Title);
            case "Commit":
                return Make(isMention ? GitHubTopic.Mentioned : GitHubTopic.Comments, isMention ? $"有人在 {repo} 的 commit 提到你" : $"{repo} 的 commit 有新留言",
                    thread.Sha.Length > 0 ? $"/commit/{thread.Sha}" : "/commits", thread.Title);
            case "RepositoryInvitation":
                return Make(GitHubTopic.Other, $"{thread.Owner} 邀請你加入 {repo}", "/invitations");
            case "RepositoryAdvisory":
                return Make(GitHubTopic.Security, $"{repo} 有安全警示", "/security/advisories", thread.Title);
            case "RepositoryVulnerabilityAlert" or "RepositoryDependabotAlertsThread":
                return Make(GitHubTopic.Security, $"{repo} 有安全警示", "/security/dependabot", thread.Title);
            default:
                return thread.Reason == "security_alert" ? Make(GitHubTopic.Security, $"{repo} 有安全警示", "/security", thread.Title) : Make(GitHubTopic.Other, $"{repo} 有新通知", "", thread.Title);
        }
    }

    // GitHub 不給結果的欄位，只寫在標題裡，例如「CI workflow run failed for main branch」。Gitify 也是這樣讀
    private static Happening ActionsResult(GitHubThread thread, Func<GitHubTopic, string, string, string, string, Happening> make)
    {
        var result = WorkflowResult().Match(thread.Title);
        var status = result.Groups["status"].Value;
        var isFailed = result.Success ? status.StartsWith("failed", StringComparison.Ordinal) : thread.Title.Contains("fail", StringComparison.OrdinalIgnoreCase);
        var outcome = isFailed ? "失敗" : status switch
        {
            "succeeded" => "成功",
            "cancelled" => "取消了",
            "skipped" => "略過了",
            _ => "有結果",
        };
        return make(
            isFailed ? GitHubTopic.ActionsFailed : GitHubTopic.ActionsOther, $"{thread.Repo} 的 Actions {outcome}", "/actions",
            result.Success ? $"{result.Groups["name"].Value}（分支 {result.Groups["branch"].Value}）" : thread.Title, "");
    }

    // GitHub 給的網址只取路徑，而且要在同一個 repo 裡。主機用使用者填的
    private static string PathOf(GitHubThread thread, string address)
    {
        try
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var given) && given.AbsolutePath.StartsWith(RepoPath(thread) + "/", StringComparison.OrdinalIgnoreCase)) return given.AbsolutePath + given.Fragment;
        }
        catch (Exception e) when (e is UriFormatException or IndexOutOfRangeException)
        {
            // 網址裡有改變文字方向的字時，Uri 會丟這兩種例外（writing-plugins.md「安全要注意什麼」）
        }

        return ItemPath(thread);
    }

    [GeneratedRegex("^(?<name>.{1,200}?) workflow run(?:, Attempt #[0-9]+)? (?<status>[a-z ]{1,40}?) for (?<branch>.{1,250}) branch$")]
    private static partial Regex WorkflowResult();

    [GeneratedRegex("^([A-Za-z0-9-]{1,60}) requested your review to deploy to an environment$")]
    private static partial Regex DeployRequest();
}
