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
}

/// <summary>主機回 401。執行中 token 失效時會遇到，呼叫端要重新登入。</summary>
internal sealed class MattermostUnauthorizedException : Exception;
