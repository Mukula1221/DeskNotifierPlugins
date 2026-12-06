namespace DeskNotifier.Plugins.Mattermost.Api;

internal sealed record Me(string Id, string Username, string FirstName, string LastName, string Nickname, MentionSettings Mentions);

internal sealed record User(string Id, string Username, string FirstName, string LastName, string Nickname);

/// <param name="Name">網址用的名稱，組訊息連結要用這個。</param>
/// <param name="DisplayName">畫面上看到的名稱，主機沒給時是空字串。</param>
internal sealed record Team(string Id, string Name, string DisplayName = "");

/// <param name="Type">"O" 公開、"P" 私人、"D" 私訊、"G" 群組私訊。</param>
internal sealed record Channel(string Id, string TeamId, string Type, string Name, string DisplayName, long LastPostAt);

/// <param name="IsMuted">notify_props.mark_unread 是 "mention" 就是靜音。</param>
/// <param name="IgnoreChannelMentions">主機原樣的字串。主機拿字串直接比，所以沒有這個欄位時是空字串，不是 "default"。</param>
internal sealed record ChannelMember(string ChannelId, long LastViewedAt, bool IsMuted, string IgnoreChannelMentions);

internal sealed record Post(string Id, string ChannelId, string RootId, string UserId, string Message, string Type, long CreateAt, bool HasFiles);

internal sealed record ThreadState(string RootId, bool IsFollowing, long LastViewedAt);

/// <summary>只照主機的 notify_props 拆開，要不要算「提到你」由比對的程式決定。</summary>
/// <param name="Keys">mention_keys 用逗號切開、去掉前後空白、跳過空字串的結果，沒有轉小寫。</param>
internal sealed record MentionSettings(IReadOnlyList<string> Keys, bool FirstNameCounts, bool ChannelWideCounts);
