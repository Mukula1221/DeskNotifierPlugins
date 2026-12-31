namespace DeskNotifier.Plugins.Jira.Api;

/// <summary>
/// 插件用到的 Jira API。自架版和雲端版的搜尋方式、使用者編號和提到人的寫法不一樣，各有一個實作。
/// 讀出來的資料一樣，所以要不要通知的規則只有一份。
/// </summary>
internal interface IJiraApi : IDisposable
{
    /// <summary>Jira 的首頁網址，結尾有斜線。</summary>
    Uri Server { get; }

    /// <summary>例如 <c>6.3.15</c>。查不到是空字串。</summary>
    string Version { get; }

    /// <summary>主機那邊現在幾點。</summary>
    DateTimeOffset ServerNow { get; }

    Task<JiraUser> GetMeAsync(CancellationToken ct);

    /// <summary>照 JQL 找單，新的在前。只有編號和更新時間。</summary>
    /// <returns>Jira 看不懂條件時是 null，例如管理員把關注功能關掉，卻用了 watcher。</returns>
    Task<IReadOnlyList<IssueStamp>?> FindUpdatedAsync(string jql, int max, CancellationToken ct);

    /// <summary>一張單的內容、留言和異動紀錄。被刪掉、沒有權限、內容太大或 Jira 自己出錯時是 null。</summary>
    Task<Issue?> GetIssueAsync(string id, CancellationToken ct);

    /// <summary>下載單上的附件。被刪掉或沒有權限時是 false。</summary>
    Task<bool> SaveAttachmentAsync(Attachment attachment, Stream destination, CancellationToken ct);

    Task<IReadOnlyList<JiraProject>> GetProjectsAsync(CancellationToken ct);

    /// <summary>留言裡提到這個人的寫法，例如 <c>[~ming]</c>。</summary>
    string MentionOf(JiraUser user);

    /// <summary>用搜尋找提到這個人的留言時，要找的字。</summary>
    string SearchWord(JiraUser user);

    /// <param name="commentId">有的話直接到那則留言。</param>
    Uri AddressOf(string key, string? commentId);
}
