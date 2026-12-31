namespace DeskNotifier.Plugins.GitHub.Api;

internal sealed record Me(string Login, long Id);

/// <summary>通知收件匣的一筆。一個 issue 或 PR 只有一筆，有新動靜時更新時間會變。</summary>
/// <param name="Reason">為什麼通知我，例如 <c>review_requested</c>。GitHub 照固定的優先順序選一個，不是這次發生的事。</param>
/// <param name="Type">例如 <c>PullRequest</c>、<c>Release</c>、<c>CheckSuite</c>。</param>
/// <param name="LastReadAt">上次讀到什麼時候，沒讀過是 null。</param>
/// <param name="Number">issue、PR、討論和 Release 的編號，GitHub 沒給是 0。</param>
/// <param name="Sha">Type 是 <c>Commit</c> 時才有。</param>
internal sealed record GitHubThread(
    string Id, string Reason, string Type, string Title, DateTimeOffset UpdatedAt, DateTimeOffset? LastReadAt, string Owner, string Repo, long Number, string Sha)
{
    public string FullName => $"{Owner}/{Repo}";

    public bool IsIssueOrPullRequest => Type is "Issue" or "PullRequest" && Number > 0;
}

/// <param name="IsComplete">false 代表還有更舊的沒讀到，不在清單上的不能當成已經讀過。</param>
/// <param name="PollInterval">GitHub 要求至少隔多久才能再查。</param>
internal sealed record Inbox(IReadOnlyList<GitHubThread> Threads, bool IsComplete, TimeSpan PollInterval);

internal enum EventKind
{
    Comment,
    /// <summary>送出 review，只留言，沒有核准也沒有要求修改。</summary>
    Review,
    Approve,
    RequestChanges,
    AskReview,
    Assign,
    Close,
    Merge,
    Reopen,
    Commit,
}

/// <summary>issue 或 PR 上發生的一件事。</summary>
/// <param name="Actor">誰做的，帳號被刪掉時是空字串。</param>
/// <param name="Body">留言的內容，或 commit 的標題。</param>
/// <param name="Address">那則留言的網址，沒有是空字串。</param>
/// <param name="Target">請誰 review、指派給誰。</param>
/// <param name="IsTeam">Target 是團隊的名稱，不是帳號。</param>
internal sealed record TimelineEvent(string Id, EventKind Kind, string Actor, DateTimeOffset At, string Body, string Address, string Target, bool IsTeam)
{
    /// <summary>Body 是哪一則留言的，查留言裡的圖片用。review 沒有自己的內容時，是旁邊第一則留言。</summary>
    public string BodyId { get; init; } = "";
}

/// <param name="Events">最近的 20 件，舊的在前。commit 的時間是寫好的時間，GitHub 不給推上來的時間。</param>
internal sealed record Subject(string Title, string Body, string Author, DateTimeOffset CreatedAt, IReadOnlyList<TimelineEvent> Events)
{
    /// <summary>issue 或 PR 自己的 GraphQL 編號，查說明裡的圖片用。</summary>
    public string Id { get; init; } = "";
}

internal sealed record Release(string Tag, string Name, string Body);
