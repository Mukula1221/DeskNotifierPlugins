namespace DeskNotifier.Plugins.GitLab.Api;

/// <param name="Name">畫面上的名字。GitLab 沒給的話是帳號，都沒有是「有人」。</param>
internal sealed record Person(long Id, string Username, string Name);

internal enum ItemKind
{
    Issue,
    MergeRequest,
}

/// <summary>哪一張 issue 或 MR。</summary>
internal sealed record ItemRef(long ProjectId, ItemKind Kind, long Iid)
{
    /// <summary>記在進度裡用的，例如 <c>7/mr/12</c>。</summary>
    public string Key => $"{ProjectId}/{(Kind == ItemKind.MergeRequest ? "mr" : "issue")}/{Iid}";
}

/// <summary>To-Do List 上還沒完成的一項。</summary>
/// <param name="Action">GitLab 原本的字，例如 <c>review_requested</c>。每一版的種類不一樣，在規則裡才對應。</param>
/// <param name="ProjectId">不屬於專案的是 0，例如 SSH key 快到期。</param>
/// <param name="Item">不是 issue 也不是 MR 時是 null。</param>
/// <param name="Branch">MR 的來源分支。</param>
/// <param name="NoteId">從留言來的才有，其他是 0。</param>
/// <param name="Body">留言的內容，不是從留言來的時候是標題。</param>
/// <param name="Address">GitLab 給的網址。只能取路徑來用，主機要用使用者填的。</param>
internal sealed record Todo(
    long Id, string Action, Person Author, DateTimeOffset At, long ProjectId, string ProjectPath, ItemRef? Item,
    string Title, string Description, string Branch, long NoteId, string Body, string Address);

/// <param name="IsComplete">false 代表還有更舊的沒讀，不在清單上的不能當成已經完成。</param>
internal sealed record TodoList(IReadOnlyList<Todo> Items, bool IsComplete);

internal enum ActivityKind
{
    Commented,
    Approved,
    /// <summary>新開的，或重新打開的。GitLab 兩種都寫 opened。</summary>
    Opened,
    Closed,
    Merged,
    Pushed,
    Other,
}

/// <summary>專案的一筆動態。</summary>
/// <param name="Key">不會變的編號，記在進度裡擋掉重複的。</param>
/// <param name="Item">不是 issue 也不是 MR 時是 null，例如推 commit、commit 上的留言。</param>
/// <param name="NoteId">留言才有，其他是 0。</param>
/// <param name="NotedOn">留言在哪一種東西上，例如 <c>Commit</c>。</param>
/// <param name="Branch">推了哪個分支。</param>
internal sealed record Activity(
    string Key, ActivityKind Kind, long ProjectId, ItemRef? Item, string Title, Person Author, DateTimeOffset At,
    long NoteId, string Body, string NotedOn, string Branch);

/// <param name="Path">完整路徑，例如 <c>shop/tools/cli</c>。</param>
/// <param name="Names">每一層的顯示名稱，用「 / 」隔開。</param>
/// <param name="Groups">所在的群組，由近到遠。個人的專案沒有群組。</param>
internal sealed record Project(long Id, string Path, string Names, IReadOnlyList<string> Groups)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>使用者在專案、群組或帳號設的通知等級。</summary>
/// <param name="Name">GitLab 原本的字：<c>watch</c>、<c>participating</c>、<c>mention</c>、<c>custom</c>、<c>disabled</c>、<c>global</c>。</param>
/// <param name="Events">等級是 custom 時，使用者勾了或取消了哪些。沒動過的不在裡面。</param>
internal sealed record NotificationLevel(string Name, IReadOnlyDictionary<string, bool> Events);

/// <param name="IsSubscribed">GitLab 判斷使用者有沒有參與，或手動打開了通知。</param>
internal sealed record Item(ItemRef Ref, string Title, string Description, long AuthorId, DateTimeOffset CreatedAt, bool IsSubscribed);

/// <param name="Source">怎麼觸發的，例如 <c>push</c>、<c>merge_request_event</c>。</param>
internal sealed record Pipeline(long Id, long ProjectId, string Status, string Branch, string Source, DateTimeOffset UpdatedAt);
