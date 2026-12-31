namespace DeskNotifier.Plugins.Mattermost.Api;

internal interface IMattermostApi : IDisposable
{
    Uri Server { get; }

    string? Token { get; set; }

    /// <summary>登入成功時設定 <see cref="Token"/>。</summary>
    Task<Me> SignInAsync(string account, string password, CancellationToken ct);

    Task<Me> GetMeAsync(CancellationToken ct);

    Task SignOutAsync(CancellationToken ct);

    Task<IReadOnlyList<Team>> GetTeamsAsync(CancellationToken ct);

    /// <summary>所有團隊加私訊、群組私訊，不重複。</summary>
    Task<IReadOnlyList<Channel>> GetMyChannelsAsync(CancellationToken ct);

    Task<IReadOnlyList<ChannelMember>> GetMyChannelMembersAsync(CancellationToken ct);

    /// <summary>建立時間晚於 <paramref name="sinceMs"/> 的訊息，舊的在前。自己分頁，每頁最多 200 則。</summary>
    Task<IReadOnlyList<Post>> GetPostsSinceAsync(string channelId, long sinceMs, CancellationToken ct);

    /// <summary>主機回 404（例如帳號被刪掉）時回傳 null，其他錯誤照常丟例外。</summary>
    Task<User?> GetUserAsync(string userId, CancellationToken ct);

    /// <summary>
    /// 自己追蹤這個討論串時回傳狀態，主機回 404（沒有追蹤或沒有這個討論串）或 403（可能是已經不在那個頻道）時回傳 null。
    /// 私訊、群組私訊的討論串沒有團隊，<paramref name="teamId"/> 傳使用者加入的任一個團隊即可，主機不檢查。
    /// </summary>
    Task<ThreadState?> GetThreadAsync(string teamId, string rootId, CancellationToken ct);

    /// <summary>討論串第一則和所有回覆，舊的在前。</summary>
    Task<IReadOnlyList<Post>> GetThreadPostsAsync(string rootId, CancellationToken ct);

    /// <summary>伺服器設定加使用者偏好，規則見 docs/mattermost-server-notes.md 第 3 題。</summary>
    Task<bool> IsCollapsedThreadsOnAsync(CancellationToken ct);

    /// <summary>頻道成員人數。達 1000 人時 @channel、@all、@here 不算（筆記第 1 題）。</summary>
    Task<int> GetChannelMemberCountAsync(string channelId, CancellationToken ct);

    /// <summary>一則訊息。找不到（被刪掉）或沒有權限時回傳 null。</summary>
    Task<Post?> GetPostAsync(string postId, CancellationToken ct);

    /// <summary>下載訊息帶的檔案。被刪掉或沒有權限時是 false。</summary>
    Task<bool> SaveFileAsync(string fileId, Stream destination, CancellationToken ct);

    /// <summary>自己在這個頻道的成員資料，要看 LastViewedAt。不在頻道裡時回傳 null。</summary>
    Task<ChannelMember?> GetMyChannelMemberAsync(string channelId, CancellationToken ct);

    /// <summary>緊接在 postId 後面的那則，沒有就是 null。collapsedThreads 時不算討論串的回覆。</summary>
    Task<Post?> GetPostAfterAsync(string channelId, string postId, bool collapsedThreads, CancellationToken ct);

    /// <summary>把頻道標成看過，和在網頁打開頻道一樣。主機找不到或不讓改時回傳 false。</summary>
    Task<bool> ViewChannelAsync(string channelId, CancellationToken ct);

    /// <summary>頻道從這則開始設回未讀。主機找不到或不讓改時回傳 false。</summary>
    Task<bool> SetPostUnreadAsync(string postId, CancellationToken ct);

    /// <summary>討論串看到 timestamp 為止。主機找不到或不讓改時回傳 false。</summary>
    Task<bool> SetThreadReadAsync(string teamId, string rootId, long timestamp, CancellationToken ct);

    /// <summary>討論串從這則開始設回未讀。主機找不到或不讓改時回傳 false。</summary>
    Task<bool> SetThreadUnreadAsync(string teamId, string rootId, string postId, CancellationToken ct);
}

/// <summary>主機回 401。執行中 token 失效時會遇到，呼叫端要重新登入。</summary>
internal sealed class MattermostUnauthorizedException : Exception;
