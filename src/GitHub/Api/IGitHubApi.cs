namespace DeskNotifier.Plugins.GitHub.Api;

/// <summary>插件用到的 GitHub API。不指定版本，GitHub 會用還在支援的最舊版本。</summary>
internal interface IGitHubApi : IDisposable
{
    /// <summary>網頁版的首頁網址，結尾有斜線。</summary>
    Uri Server { get; }

    /// <summary>主機那邊現在幾點。</summary>
    DateTimeOffset ServerNow { get; }

    Task<Me> GetMeAsync(CancellationToken ct);

    /// <summary>還沒讀的通知，最近更新的在前。</summary>
    /// <param name="since">只要這之後更新過的。</param>
    Task<Inbox> GetUnreadAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>issue 和 PR 上最近發生的事。查不到的（沒有權限、GraphQL 不能用）不在結果裡。</summary>
    /// <returns>key 是 <see cref="GitHubThread.Id"/>。</returns>
    Task<IReadOnlyDictionary<string, Subject>> GetSubjectsAsync(IReadOnlyList<GitHubThread> threads, CancellationToken ct);

    /// <summary>
    /// 一則留言或說明轉成網頁的樣子。裡面上傳的圖片換成簽章過的網址，不用登入就抓得到，5 分鐘後失效。沒有權限或被刪掉時是空字串。
    /// </summary>
    /// <param name="id">留言、review、issue 或 PR 的 GraphQL 編號。</param>
    Task<string> GetHtmlAsync(string id, CancellationToken ct);

    /// <summary>下載一個檔案，不帶登入資料。被刪掉或過期時是 false。</summary>
    Task<bool> SaveFileAsync(Uri address, Stream destination, CancellationToken ct);

    /// <summary>沒有權限或被刪掉時是 null。</summary>
    Task<Release?> GetReleaseAsync(string owner, string repo, long id, CancellationToken ct);

    /// <summary>收件匣的一筆標成已讀。GitHub 只能整筆一起標，所以有還沒看過的新動靜時不標。</summary>
    /// <param name="upTo">看過的更新時間。</param>
    /// <returns>有新動靜而沒有標時是 false。那一筆不在了也算標好了。</returns>
    Task<bool> MarkReadAsync(string threadId, DateTimeOffset upTo, CancellationToken ct);

    /// <summary>可能會通知我的 repo：最近收過通知的、Watch 的、有權限的。</summary>
    Task<IReadOnlyList<string>> GetReposAsync(CancellationToken ct);
}
