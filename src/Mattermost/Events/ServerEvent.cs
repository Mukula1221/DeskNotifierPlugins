using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Events;

internal abstract record ServerEvent;

/// <summary>連線完成，認證通過後主機推的第一個事件。</summary>
internal sealed record Hello : ServerEvent;

/// <param name="ChannelType">"O" 公開、"P" 私人、"D" 私訊、"G" 群組私訊。</param>
/// <param name="TeamId">私訊和群組私訊是空字串。</param>
/// <param name="ChannelDisplayName">私訊是 @寄件人帳號，標題不要用這個。</param>
/// <param name="Mentions">主機把自己列入時是自己的識別碼，沒列入時是空清單。</param>
/// <param name="Followers">同 <paramref name="Mentions"/>，判斷追蹤不要靠這個。</param>
/// <param name="SenderName">@寄件人帳號，只能當查不到使用者時的備用。</param>
internal sealed record Posted(
    Post Post, string ChannelType, string TeamId, string ChannelDisplayName,
    IReadOnlyList<string> Mentions, IReadOnlyList<string> Followers, string SenderName) : ServerEvent;

/// <param name="ChannelTimes">頻道識別碼對應毫秒時間，這個時間以前的訊息算已讀。</param>
internal sealed record ChannelsViewed(IReadOnlyDictionary<string, long> ChannelTimes) : ServerEvent;

/// <param name="RootId">討論串第一則的識別碼。</param>
internal sealed record ThreadViewed(string RootId, long Timestamp) : ServerEvent;

/// <summary>thread_read_changed 沒帶 thread_id：一次把整個團隊或整個頻道的討論串標成已讀。</summary>
/// <param name="TeamId">broadcast.team_id，沒有時是空字串。</param>
/// <param name="ChannelId">broadcast.channel_id，沒有時是空字串。團隊範圍的事件是空字串。</param>
/// <param name="Timestamp">data.timestamp，主機沒給時是 null。</param>
internal sealed record AllThreadsViewed(string TeamId, string ChannelId, long? Timestamp) : ServerEvent;

/// <param name="RootId">空字串代表刪的是討論串第一則，主機會連回覆一起刪，但只推第一則。</param>
internal sealed record PostDeleted(string PostId, string RootId) : ServerEvent;

/// <param name="UserId">user_updated 是被改的使用者，其他事件是 null。</param>
internal sealed record SettingsChanged(string? UserId) : ServerEvent;

/// <summary>主機回應認證失敗。</summary>
internal sealed record Unauthorized : ServerEvent;

/// <summary>在工具標的已讀、未讀。不是主機推來的，和主機的事件放進同一個佇列照順序處理。</summary>
internal sealed record ReadChangesArrived(IReadOnlyList<ReadChange> Changes) : ServerEvent;

/// <summary>看不懂的一則事件。不帶內容，內容裡可能有訊息文字。</summary>
internal sealed record UnreadableEvent : ServerEvent;
