using DeskNotifier.Plugins.Mattermost.Api;

namespace DeskNotifier.Plugins.Mattermost.Rules;

internal enum MessageCategory { Direct, Group, Mention, ThreadReply, WatchedChannel }

/// <summary>設定欄位「通知內容」，名稱和選項照 Mattermost 網頁版的桌面通知設定。</summary>
internal enum NotifyLevel { All, Mention, None }

internal static class NotifyLevels
{
    /// <summary>沒存過（舊版的設定）或看不懂的值當成「所有的新訊息」，跟加這個欄位之前一樣。</summary>
    public static NotifyLevel Parse(string saved) => saved switch
    {
        "mention" => NotifyLevel.Mention,
        "none" => NotifyLevel.None,
        _ => NotifyLevel.All,
    };
}

/// <param name="IsFollowingThread">這則是回覆，而且使用者追蹤那個討論串。</param>
/// <param name="ThreadRepliesEnabled">設定欄位「討論串有新回覆時通知」。</param>
/// <param name="QuietChannelIds">設定欄位「這些頻道不用每則都通知」。</param>
/// <param name="Level">設定欄位「通知內容」。</param>
/// <param name="ChannelTooLargeForChannelWide">頻道成員達 1000 人，@channel、@all、@here 不算（筆記第 1 題）。人數由呼叫端查。</param>
internal sealed record MessageFacts(
    Post Post, Channel Channel, ChannelMember Member, Me Me,
    bool IsFollowingThread,
    bool ThreadRepliesEnabled,
    IReadOnlySet<string> QuietChannelIds,
    bool ChannelTooLargeForChannelWide = false,
    NotifyLevel Level = NotifyLevel.All);

/// <summary>
/// 決定一則訊息要不要跳、歸成哪一種。順序和理由見設計文件第 6 節、docs/mattermost-server-notes.md 第 2、8 題。
/// </summary>
internal static class MessageClassifier
{
    public static MessageCategory? Classify(MessageFacts facts) => facts.Level switch
    {
        NotifyLevel.None => null,
        NotifyLevel.Mention when ClassifyAll(facts) == MessageCategory.WatchedChannel => null,
        _ => ClassifyAll(facts),
    };

    private static MessageCategory? ClassifyAll(MessageFacts facts)
    {
        var post = facts.Post;

        // 整合程式用你的帳號發的訊息，網頁版照跳
        if (post.UserId == facts.Me.Id && !post.FromWebhook) return null;

        var addedMe = post.Type == "system_add_to_channel" && post.AddedUserId == facts.Me.Id;
        if (post.Type.StartsWith("system_", StringComparison.Ordinal) && !addedMe) return null;

        var isReply = post.RootId.Length > 0;
        var quiet = facts.QuietChannelIds.Contains(facts.Channel.Id);
        var followedReply = isReply && facts.IsFollowingThread && facts.ThreadRepliesEnabled;

        // 網頁版的靜音檢查排在頻道種類和提到你之前，所以靜音的頻道什麼都不跳，除非帶 force_notification
        if (facts.Member.IsMuted && !post.ForceNotification) return null;

        if (addedMe) return MessageCategory.Mention;
        if (facts.Channel.Type == "D") return MessageCategory.Direct;
        if (facts.Channel.Type == "G") return MessageCategory.Group;
        if (MentionsMe(facts)) return MessageCategory.Mention;
        if (followedReply) return MessageCategory.ThreadReply;
        if (!isReply && !quiet) return MessageCategory.WatchedChannel;
        return null;
    }

    /// <summary>訊息和附件的文字有沒有提到自己，比對規則和 <see cref="Classify"/> 一樣。即時收到時拿來和主機的 mentions 比對。</summary>
    internal static bool MentionsMe(MessageFacts facts) =>
        MentionsMe(facts, ChannelWideAllowed(facts) && !facts.ChannelTooLargeForChannelWide);

    /// <summary>
    /// 只有整個頻道的提及會讓結果變成「提到你」時才是 true。呼叫端靠這個決定要不要多查一次頻道人數。
    /// </summary>
    internal static bool ChannelWideMentionDecides(MessageFacts facts) =>
        ChannelWideAllowed(facts) && MentionsMe(facts, channelWideAllowed: true) && !MentionsMe(facts, channelWideAllowed: false);

    // 伺服器把訊息和每個附件欄位各自當一段 Markdown 解析（筆記第 1 題），所以逐段比對，不接成一個字串。
    // 接起來的話，某一段有沒關閉的程式碼圍欄，會吃掉後面的段落
    private static bool MentionsMe(MessageFacts facts, bool channelWideAllowed) =>
        TextsToSearch(facts.Post).Any(text => MentionDetector.MentionsMe(text, facts.Me, channelWideAllowed));

    private static bool ChannelWideAllowed(MessageFacts facts)
    {
        var ignoreChannelMentions = facts.Member.IgnoreChannelMentions == "on"
            || (facts.Member.IsMuted && facts.Member.IgnoreChannelMentions == "default");
        return facts.Me.Mentions.ChannelWideCounts && !ignoreChannelMentions;
    }

    // 附件的 fallback 是給不支援卡片的用戶端看的替代文字，伺服器不比對
    private static IEnumerable<string> TextsToSearch(Post post)
    {
        yield return post.Message;
        foreach (var attachment in post.Attachments)
        {
            yield return attachment.Pretext;
            yield return attachment.Text;
            foreach (var value in attachment.FieldValues) yield return value;
        }
    }
}
