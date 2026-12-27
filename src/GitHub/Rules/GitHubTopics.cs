using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Rules;

/// <summary>「要通知的事」的每一種。</summary>
internal enum GitHubTopic
{
    Review,
    Assigned,
    Mentioned,
    TeamMentioned,
    Reviewed,
    Comments,
    NewIssue,
    NewPullRequest,
    IssueState,
    PullRequestState,
    PullRequestPushed,
    Releases,
    Discussions,
    ActionsFailed,
    ActionsOther,
    Security,
    /// <summary>其他，包含以後 GitHub 新增的種類。</summary>
    Other,
    /// <summary>issue 或 PR 有新動靜，但是查不到是什麼事。不在畫面上，留言、狀態這些只要有一種打開就通知。</summary>
    Unknown,
}

internal static class GitHubTopics
{
    private static readonly GitHubTopic[] WhatCouldHaveHappened =
    [
        GitHubTopic.Reviewed, GitHubTopic.Comments, GitHubTopic.NewIssue, GitHubTopic.NewPullRequest, GitHubTopic.IssueState, GitHubTopic.PullRequestState, GitHubTopic.PullRequestPushed,
    ];

    public static TopicList<GitHubTopic> All { get; } = new("topics", "要通知的事",
        new(GitHubTopic.Review, "review", "請我 review、請我核准部署", IsOn: true),
        new(GitHubTopic.Assigned, "assigned", "指派給我", IsOn: true),
        new(GitHubTopic.Mentioned, "mentioned", "提到我", IsOn: true),
        new(GitHubTopic.TeamMentioned, "teamMentioned", "提到我的團隊", IsOn: true),
        new(GitHubTopic.Reviewed, "reviewed", "PR 的審查結果：核准、要求修改", IsOn: true),
        new(GitHubTopic.Comments, "comments", "留言", IsOn: true),
        new(GitHubTopic.NewIssue, "newIssue", "新的 issue", IsOn: true),
        new(GitHubTopic.NewPullRequest, "newPr", "新的 PR", IsOn: true),
        new(GitHubTopic.IssueState, "issueState", "Issue 關閉、重新打開", IsOn: true),
        new(GitHubTopic.PullRequestState, "prState", "PR 合併、關閉、重新打開", IsOn: true),
        new(GitHubTopic.PullRequestPushed, "prPushed", "PR 有新的 commit", IsOn: false),
        new(GitHubTopic.Releases, "releases", "新版本（Release）", IsOn: true),
        new(GitHubTopic.Discussions, "discussions", "討論區（Discussions）", IsOn: true),
        new(GitHubTopic.ActionsFailed, "actionsFailed", "Actions 失敗", IsOn: true),
        new(GitHubTopic.ActionsOther, "actionsOther", "Actions 成功、取消", IsOn: false),
        new(GitHubTopic.Security, "security", "安全警示", IsOn: true),
        new(GitHubTopic.Other, "other", "其他", IsOn: true));

    public static bool Allows(IReadOnlySet<GitHubTopic> chosen, GitHubTopic topic) => topic == GitHubTopic.Unknown ? chosen.Overlaps(WhatCouldHaveHappened) : chosen.Contains(topic);

    /// <summary>主程式合併通知時用的名稱，例如「你不在時有 3 則留言」。</summary>
    public static NotificationKind KindOf(GitHubTopic topic) => new("則", topic switch
    {
        GitHubTopic.Review => "請你 review",
        GitHubTopic.Assigned => "指派給你",
        GitHubTopic.Mentioned or GitHubTopic.TeamMentioned => "提到你",
        GitHubTopic.Reviewed => "審查結果",
        GitHubTopic.Comments => "留言",
        GitHubTopic.NewIssue or GitHubTopic.IssueState => "issue",
        GitHubTopic.NewPullRequest or GitHubTopic.PullRequestState or GitHubTopic.PullRequestPushed => "PR",
        GitHubTopic.Releases => "新版本",
        GitHubTopic.Discussions => "討論",
        GitHubTopic.ActionsFailed or GitHubTopic.ActionsOther => "Actions 結果",
        GitHubTopic.Security => "安全警示",
        _ => "通知",
    });
}
