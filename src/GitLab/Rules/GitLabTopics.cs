using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Rules;

/// <summary>「要通知的事」的每一種。</summary>
internal enum GitLabTopic
{
    Review,
    Assigned,
    Mentioned,
    Reviewed,
    Blocked,
    /// <summary>失敗和修好了。</summary>
    PipelineFailed,
    PipelineSucceeded,
    Comments,
    NewIssue,
    NewMergeRequest,
    IssueState,
    MergeRequestState,
    MergeRequestPushed,
    /// <summary>其他待辦，包含以後 GitLab 新增的種類。</summary>
    Other,
}

internal static class GitLabTopics
{
    public static TopicList<GitLabTopic> All { get; } = new("topics", "要通知的事",
        new(GitLabTopic.Review, "review", "請我 review、請我核准", IsOn: true),
        new(GitLabTopic.Assigned, "assigned", "指派給我", IsOn: true),
        new(GitLabTopic.Mentioned, "mentioned", "提到我", IsOn: true),
        new(GitLabTopic.Reviewed, "reviewed", "MR 的審查結果：核准、要求修改", IsOn: true),
        new(GitLabTopic.Blocked, "blocked", "我的 MR 不能合併", IsOn: true),
        new(GitLabTopic.PipelineFailed, "pipelineFailed", "Pipeline 失敗、修好", IsOn: true),
        new(GitLabTopic.PipelineSucceeded, "pipelineSucceeded", "Pipeline 成功", IsOn: false),
        new(GitLabTopic.Comments, "comments", "留言", IsOn: true),
        new(GitLabTopic.NewIssue, "newIssue", "新的 issue", IsOn: true),
        new(GitLabTopic.NewMergeRequest, "newMr", "新的 MR", IsOn: true),
        new(GitLabTopic.IssueState, "issueState", "Issue 關閉、重新打開", IsOn: true),
        new(GitLabTopic.MergeRequestState, "mrState", "MR 合併、關閉、重新打開", IsOn: true),
        new(GitLabTopic.MergeRequestPushed, "mrPushed", "MR 有新的 commit", IsOn: false),
        new(GitLabTopic.Other, "other", "其他待辦", IsOn: true));

    /// <summary>主程式合併通知時用的名稱，例如「你不在時有 3 則留言」。</summary>
    public static NotificationKind KindOf(GitLabTopic topic) => new("則", topic switch
    {
        GitLabTopic.Review => "請你 review",
        GitLabTopic.Assigned => "指派給你",
        GitLabTopic.Mentioned => "提到你",
        GitLabTopic.Reviewed => "審查結果",
        GitLabTopic.Blocked => "MR 不能合併",
        GitLabTopic.PipelineFailed or GitLabTopic.PipelineSucceeded => "pipeline",
        GitLabTopic.Comments => "留言",
        GitLabTopic.NewIssue or GitLabTopic.IssueState => "issue",
        GitLabTopic.NewMergeRequest or GitLabTopic.MergeRequestState or GitLabTopic.MergeRequestPushed => "MR",
        _ => "待辦",
    });
}
