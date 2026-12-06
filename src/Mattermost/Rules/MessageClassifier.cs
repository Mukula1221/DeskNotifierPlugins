using DeskNotifier.Plugins.Mattermost.Api;

namespace DeskNotifier.Plugins.Mattermost.Rules;

internal enum MessageCategory { Direct, Group, Mention, ThreadReply, WatchedChannel }

/// <param name="IsFollowingThread">這則是回覆，而且使用者追蹤那個討論串。</param>
/// <param name="ThreadRepliesEnabled">設定欄位「討論串有新回覆時通知」。</param>
/// <param name="WatchedChannelIds">設定欄位「這些頻道的每則訊息都通知」。</param>
internal sealed record MessageFacts(
    Post Post, Channel Channel, ChannelMember Member, Me Me,
    bool IsFollowingThread,
    bool ThreadRepliesEnabled,
    IReadOnlySet<string> WatchedChannelIds);

/// <summary>
/// 決定一則訊息要不要跳、歸成哪一種。順序和理由見設計文件第 6 節、docs/mattermost-server-notes.md 第 2、8 題。
/// 頻道成員達 1000 人時 @channel 不算的限制，這裡拿不到人數，由呼叫端處理。
/// </summary>
internal static class MessageClassifier
{
    public static MessageCategory? Classify(MessageFacts facts)
    {
        var post = facts.Post;

        // 整合程式用你的帳號發的訊息，網頁版照跳
        if (post.UserId == facts.Me.Id && !post.FromWebhook) return null;

        var addedMe = post.Type == "system_add_to_channel" && post.AddedUserId == facts.Me.Id;
        if (post.Type.StartsWith("system_", StringComparison.Ordinal) && !addedMe) return null;

        var isReply = post.RootId.Length > 0;
        var watched = facts.WatchedChannelIds.Contains(facts.Channel.Id);
        var followedReply = isReply && facts.IsFollowingThread && facts.ThreadRepliesEnabled;

        // 網頁版的靜音檢查排在頻道種類和提到你之前，所以靜音的私訊、提到你都不跳
        if (facts.Member.IsMuted && !post.ForceNotification)
        {
            if (addedMe || !watched) return null;
            if (!isReply) return MessageCategory.WatchedChannel;
            return followedReply ? MessageCategory.ThreadReply : null;
        }

        if (addedMe) return MessageCategory.Mention;
        if (facts.Channel.Type == "D") return MessageCategory.Direct;
        if (facts.Channel.Type == "G") return MessageCategory.Group;
        if (MentionsMe(facts)) return MessageCategory.Mention;
        if (followedReply) return MessageCategory.ThreadReply;
        if (!isReply && watched) return MessageCategory.WatchedChannel;
        return null;
    }

    // 伺服器把訊息和每個附件欄位各自當一段 Markdown 解析（筆記第 1 題），所以逐段比對，不接成一個字串。
    // 接起來的話，某一段有沒關閉的程式碼圍欄，會吃掉後面的段落
    private static bool MentionsMe(MessageFacts facts)
    {
        var me = facts.Me;
        var ignoreChannelMentions = facts.Member.IgnoreChannelMentions == "on"
            || (facts.Member.IsMuted && facts.Member.IgnoreChannelMentions == "default");
        var channelWideAllowed = me.Mentions.ChannelWideCounts && !ignoreChannelMentions;

        return TextsToSearch(facts.Post).Any(text => MentionDetector.MentionsMe(text, me, channelWideAllowed));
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
