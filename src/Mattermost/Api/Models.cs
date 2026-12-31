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

/// <param name="FromWebhook">props.from_webhook 是 "true"：整合程式用某個帳號發的訊息，用你的帳號發也算。</param>
/// <param name="ForceNotification">props.force_notification 為 true：網頁版不看靜音照跳。</param>
/// <param name="AddedUserId">props.addedUserId：system_add_to_channel 訊息裡被加進頻道的人，沒有時是空字串。</param>
/// <param name="Attachments">props.attachments：整合程式帶的附件卡片，沒有時是空清單。</param>
/// <param name="Files">metadata.files：訊息帶的檔案。舊的主機或沒有檔案時是空清單，有沒有檔案要看 <paramref name="HasFiles"/>。</param>
internal sealed record Post(
    string Id, string ChannelId, string RootId, string UserId, string Message, string Type, long CreateAt, bool HasFiles,
    bool FromWebhook, bool ForceNotification, string AddedUserId, IReadOnlyList<PostAttachment> Attachments, IReadOnlyList<PostFile> Files);

/// <param name="Size">bytes，主機沒給時是 null。</param>
internal sealed record PostFile(string Name, long? Size)
{
    public string Id { get; init; } = "";

    /// <summary>例如 <c>image/png</c>，主機沒給時是空字串。</summary>
    public string MimeType { get; init; } = "";

    /// <summary>閱讀畫面顯示得出來的圖片。</summary>
    public bool IsImage => Id.Length > 0 && MimeType is "image/png" or "image/jpeg" or "image/gif" or "image/webp";

    /// <summary>可以在閱讀畫面播放的影片。</summary>
    public bool IsVideo => Id.Length > 0 && MimeType is "video/mp4" or "video/webm" or "video/quicktime" or "video/x-m4v";
}

/// <param name="Fields">附件的 fields。value 不是字串的欄位不在裡面。</param>
internal sealed record PostAttachment(string Fallback, string Pretext, string Text, IReadOnlyList<AttachmentField> Fields)
{
    /// <summary>卡片的標題，沒有時是空字串。</summary>
    public string Title { get; init; } = "";

    /// <summary>欄位的值，伺服器比對「提到你」時看這些，不看欄位名稱。</summary>
    public IEnumerable<string> FieldValues => Fields.Select(f => f.Value).Where(v => v.Length > 0);
}

/// <param name="Title">欄位名稱，沒有時是空字串。</param>
internal sealed record AttachmentField(string Title, string Value);

internal sealed record ThreadState(string RootId, bool IsFollowing, long LastViewedAt);

/// <summary>只照主機的 notify_props 拆開，要不要算「提到你」由比對的程式決定。</summary>
/// <param name="Keys">mention_keys 用逗號切開、去掉前後空白、跳過空字串的結果，沒有轉小寫。</param>
internal sealed record MentionSettings(IReadOnlyList<string> Keys, bool FirstNameCounts, bool ChannelWideCounts);
