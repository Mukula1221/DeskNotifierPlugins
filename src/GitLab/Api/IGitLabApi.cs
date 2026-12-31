namespace DeskNotifier.Plugins.GitLab.Api;

/// <summary>
/// 插件用到的 GitLab API。13.0 到現在的每一版都是同一組網址，差別只有多或少幾個欄位，在讀的時候處理掉。
/// 回傳 null 的意思是查不到：被刪掉、沒有權限、專案沒有打開那個功能，或資料太多 GitLab 自己查到逾時（回 500）。
/// </summary>
internal interface IGitLabApi : IDisposable
{
    /// <summary>GitLab 的首頁網址，結尾有斜線。</summary>
    Uri Server { get; }

    /// <summary>主機那邊現在幾點。</summary>
    DateTimeOffset ServerNow { get; }

    /// <summary>例如 <c>18.5.1-ee</c>。查不到是空字串。</summary>
    Task<string> GetVersionAsync(CancellationToken ct);

    Task<Person> GetMeAsync(CancellationToken ct);

    /// <summary>還沒完成的待辦，新的在前。</summary>
    Task<TodoList> GetPendingTodosAsync(CancellationToken ct);

    /// <summary>所有專案最新的 20 筆動態，新的在前。20 筆是 GitLab 固定的，沒有下一頁。</summary>
    Task<IReadOnlyList<Activity>> GetLatestActivitiesAsync(CancellationToken ct);

    /// <summary>一個專案從 <paramref name="since"/> 到現在的動態，新的在前。</summary>
    Task<IReadOnlyList<Activity>?> GetProjectActivitiesAsync(long projectId, DateTimeOffset since, CancellationToken ct);

    /// <summary>使用者是成員的專案，最近有動靜的在前。</summary>
    /// <param name="activeSince">只要這之後有動靜的，null 代表全部。</param>
    Task<IReadOnlyList<Project>> GetProjectsAsync(DateTimeOffset? activeSince, int max, CancellationToken ct);

    Task<Project?> GetProjectAsync(long projectId, CancellationToken ct);

    Task<NotificationLevel?> GetProjectLevelAsync(long projectId, CancellationToken ct);

    Task<NotificationLevel?> GetGroupLevelAsync(string path, CancellationToken ct);

    Task<NotificationLevel> GetGlobalLevelAsync(CancellationToken ct);

    Task<Item?> GetItemAsync(ItemRef item, CancellationToken ct);

    /// <summary>從這個分支開出來、還沒合併的 MR。</summary>
    Task<Item?> FindMergeRequestAsync(long projectId, string branch, CancellationToken ct);

    /// <summary>某個人觸發的 pipeline，新的在前。</summary>
    Task<IReadOnlyList<Pipeline>?> GetPipelinesAsync(long projectId, string username, DateTimeOffset since, CancellationToken ct);

    /// <summary>同一個分支的上一個 pipeline 是 <c>success</c> 還是 <c>failed</c>。沒有上一個是 null。</summary>
    Task<string?> GetPreviousStatusAsync(Pipeline pipeline, CancellationToken ct);

    /// <summary>下載留言裡上傳的檔案，17.4 以上才有。更舊的版本、被刪掉或沒有權限時是 false。</summary>
    Task<bool> SaveUploadAsync(Upload upload, Stream destination, CancellationToken ct);

    /// <summary>待辦標成完成。已經完成或不存在時回傳 false。</summary>
    Task<bool> MarkDoneAsync(long todoId, CancellationToken ct);
}
