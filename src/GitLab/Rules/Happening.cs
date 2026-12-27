using DeskNotifier.Plugins.GitLab.Api;

namespace DeskNotifier.Plugins.GitLab.Rules;

/// <summary>發生了什麼事。</summary>
internal enum Verb
{
    AskReview,
    AskApproval,
    Assign,
    Mention,
    Comment,
    Approve,
    RequestChanges,
    Review,
    Open,
    Close,
    Merge,
    Reopen,
    Push,
    CannotMerge,
    LeaveMergeTrain,
    PipelineFailed,
    PipelineFixed,
    PipelineSucceeded,
    AskAccess,
    KeyExpired,
    KeyExpiring,
    Other,
}

/// <summary>一件可能要通知的事。待辦、動態和 pipeline 都轉成這個，之後的規則只有一份。</summary>
/// <param name="Id">通知的識別碼，同一件事每次都一樣。</param>
internal sealed record Happening(string Id, Verb Verb, DateTimeOffset At)
{
    public Person? Author { get; init; }

    /// <summary>不屬於專案的是 0。</summary>
    public long ProjectId { get; init; }

    public ItemRef? Item { get; init; }

    /// <summary>issue 或 MR 的標題，內文的第一行。</summary>
    public string Subject { get; init; } = "";

    /// <summary>留言或說明，Markdown。</summary>
    public string Text { get; init; } = "";

    public long NoteId { get; init; }

    /// <summary>留言不在 issue 也不在 MR 上時，在哪一種東西上，例如 <c>Commit</c>。</summary>
    public string NotedOn { get; init; } = "";

    /// <summary>pipeline 跑的是哪個分支。</summary>
    public string Branch { get; init; } = "";

    /// <summary>從待辦來的才有。待辦完成時，通知也要標成已讀。</summary>
    public long TodoId { get; init; }

    public long PipelineId { get; init; }

    /// <summary>GitLab 給的網址，組不出網址的待辦才用。</summary>
    public string Address { get; init; } = "";

    /// <summary>已經知道跟使用者有關，不用再問 GitLab 有沒有參與。</summary>
    public bool Participates { get; init; }

    public bool IsMergeRequest => Item?.Kind == ItemKind.MergeRequest;

    public GitLabTopic Topic => Verb switch
    {
        Verb.AskReview or Verb.AskApproval => GitLabTopic.Review,
        Verb.Assign => GitLabTopic.Assigned,
        Verb.Mention => GitLabTopic.Mentioned,
        Verb.Comment => GitLabTopic.Comments,
        Verb.Approve or Verb.RequestChanges or Verb.Review => GitLabTopic.Reviewed,
        Verb.Open => IsMergeRequest ? GitLabTopic.NewMergeRequest : GitLabTopic.NewIssue,
        Verb.Close or Verb.Merge or Verb.Reopen => IsMergeRequest ? GitLabTopic.MergeRequestState : GitLabTopic.IssueState,
        Verb.Push => GitLabTopic.MergeRequestPushed,
        Verb.CannotMerge or Verb.LeaveMergeTrain => GitLabTopic.Blocked,
        Verb.PipelineFailed or Verb.PipelineFixed => GitLabTopic.PipelineFailed,
        Verb.PipelineSucceeded => GitLabTopic.PipelineSucceeded,
        _ => GitLabTopic.Other,
    };

    /// <summary>GitLab 的 Custom 裡對應的那一項。</summary>
    public string GitLabEvent => Verb switch
    {
        Verb.Comment => "new_note",
        Verb.Open => IsMergeRequest ? "new_merge_request" : "new_issue",
        Verb.Close => IsMergeRequest ? "close_merge_request" : "close_issue",
        Verb.Reopen => IsMergeRequest ? "reopen_merge_request" : "reopen_issue",
        Verb.Merge => "merge_merge_request",
        Verb.PipelineFailed => "failed_pipeline",
        Verb.PipelineFixed => "fixed_pipeline",
        _ => "",
    };

    /// <returns>自己按「Add to To-Do List」的是 null，不用通知。</returns>
    public static Happening? From(Todo todo, Person me)
    {
        Verb? verb = todo.Action switch
        {
            "review_requested" => Verb.AskReview,
            "approval_required" or "added_approver" => Verb.AskApproval,
            "assigned" => Verb.Assign,
            "mentioned" or "directly_addressed" => Verb.Mention,
            "review_submitted" => Verb.Review,
            "review_approved" => Verb.Approve,
            "review_changes_requested" => Verb.RequestChanges,
            "unmergeable" => Verb.CannotMerge,
            "merge_train_removed" => Verb.LeaveMergeTrain,
            "build_failed" => Verb.PipelineFailed,
            "member_access_requested" => Verb.AskAccess,
            "ssh_key_expired" => Verb.KeyExpired,
            "ssh_key_expiring_soon" => Verb.KeyExpiring,
            "marked" => null,
            _ => Verb.Other,
        };

        // 自己指派給自己這類不用通知。pipeline 失敗、不能合併和 SSH key 的待辦，GitLab 把作者寫成自己，要通知
        if (verb is null || (todo.Author.Id == me.Id && verb is Verb.AskReview or Verb.AskApproval or Verb.Assign or Verb.Mention)) return null;

        return new Happening(todo.NoteId > 0 ? $"note-{todo.NoteId}" : $"todo-{todo.Id}", verb.Value, todo.At)
        {
            Author = todo.Author, ProjectId = todo.ProjectId, Item = todo.Item, Subject = todo.Title.Length > 0 ? todo.Title : todo.NoteId > 0 ? "" : todo.Body,
            Text = todo.NoteId > 0 ? todo.Body : verb is Verb.AskReview or Verb.AskApproval or Verb.Assign or Verb.Mention ? todo.Description : "",
            NoteId = todo.NoteId, TodoId = todo.Id, Address = todo.Address, Branch = todo.Branch, Participates = true,
        };
    }

    /// <summary>別人留的言、核准、關閉和合併。開新的和推 commit 要再問 GitLab 才知道細節，由呼叫端處理。</summary>
    public static Happening? From(Activity activity, Person me)
    {
        Verb? verb = activity.Kind switch
        {
            ActivityKind.Commented => TextTools.Mentions(activity.Body, me.Username) ? Verb.Mention : Verb.Comment,
            ActivityKind.Approved => Verb.Approve,
            ActivityKind.Opened => Verb.Open,
            ActivityKind.Closed => Verb.Close,
            ActivityKind.Merged => Verb.Merge,
            _ => null,
        };
        if (verb is null) return null;

        return new Happening(activity.NoteId > 0 ? $"note-{activity.NoteId}" : $"event-{activity.Key}", verb.Value, activity.At)
        {
            Author = activity.Author, ProjectId = activity.ProjectId, Item = activity.Item, Subject = activity.Title, Text = activity.Body,
            NoteId = activity.NoteId, NotedOn = activity.Item is null ? activity.NotedOn : "",
        };
    }
}
