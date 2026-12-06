using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Rules;

namespace DeskNotifier.Plugins.Mattermost.Tests.Rules;

public class MessageClassifierTests
{
    private static readonly Me Ming = new("me", "ming", "小明", "王", "", new MentionSettings([], false, true));

    private static Post PostOf(string message = "hello", string userId = "u2", string rootId = "", string type = "", bool fromWebhook = false,
        bool force = false, string addedUserId = "", IReadOnlyList<PostAttachment>? attachments = null) =>
        new("p1", "c1", rootId, userId, message, type, 100, false, fromWebhook, force, addedUserId, attachments ?? []);

    private static MessageFacts Facts(Post? post = null, string channelType = "O", bool muted = false, bool following = false, bool threadsOn = true,
        bool watched = false, string ignoreChannelMentions = "", bool tooLarge = false) =>
        new(post ?? PostOf(), new Channel("c1", "t1", channelType, "town", "測試環境", 0), new ChannelMember("c1", 0, muted, ignoreChannelMentions), Ming,
            following, threadsOn, watched ? new HashSet<string> { "c1" } : new HashSet<string>(), tooLarge);

    private static MessageCategory? Classify(MessageFacts facts) => MessageClassifier.Classify(facts);

    [Fact] public void OwnMessage_IsIgnored() => Assert.Null(Classify(Facts(PostOf(userId: "me"), channelType: "D")));

    [Fact] public void WebhookFromMyAccount_Notifies() =>
        Assert.Equal(MessageCategory.Direct, Classify(Facts(PostOf(userId: "me", fromWebhook: true), channelType: "D")));

    [Fact] public void SystemMessage_IsIgnored() => Assert.Null(Classify(Facts(PostOf("@ming", type: "system_join_channel"))));

    [Fact] public void AddedMeToChannel_IsMention() =>
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("某某把你加進頻道", type: "system_add_to_channel", addedUserId: "me"))));

    [Fact] public void AddedSomeoneElseToChannel_IsIgnored() =>
        Assert.Null(Classify(Facts(PostOf("某某把別人加進頻道", type: "system_add_to_channel", addedUserId: "u9"))));

    [Fact] public void AddedMeToMutedChannel_IsIgnored() =>
        Assert.Null(Classify(Facts(PostOf("某某把你加進頻道", type: "system_add_to_channel", addedUserId: "me"), muted: true)));

    [Fact] public void DirectMessage_IsDirect() => Assert.Equal(MessageCategory.Direct, Classify(Facts(channelType: "D")));

    [Fact] public void GroupMessage_IsGroup() => Assert.Equal(MessageCategory.Group, Classify(Facts(channelType: "G")));

    // 一則只歸一種，私訊優先
    [Fact] public void DirectThatMentionsMe_IsStillDirect() =>
        Assert.Equal(MessageCategory.Direct, Classify(Facts(PostOf("@ming 看一下"), channelType: "D")));

    [Fact] public void ChannelMention_IsMention() =>
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("@ming 看一下"))));

    // 提到你優先於討論串回覆
    [Fact] public void MentionInThreadReply_IsMention() =>
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("@ming 看一下", rootId: "r"), following: true)));

    [Fact] public void MentionInAttachmentText_IsMention()
    {
        var card = new PostAttachment("fb", "", "請 @ming 看一下", []);
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("", attachments: [card]))));
    }

    [Fact] public void MentionInAttachmentFieldValue_IsMention()
    {
        var card = new PostAttachment("fb", "", "", ["@ming"]);
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("", attachments: [card]))));
    }

    [Fact] public void MentionOnlyInAttachmentFallback_IsIgnored()
    {
        var card = new PostAttachment("@ming", "", "", []);
        Assert.Null(Classify(Facts(PostOf("", attachments: [card]))));
    }

    [Fact] public void ChannelWideMention_FollowsChannelIgnoreSetting()
    {
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("@channel 開會"))));
        Assert.Null(Classify(Facts(PostOf("@channel 開會"), ignoreChannelMentions: "on")));
    }

    // 筆記第 1 題：頻道成員達 1000 人時整個頻道的提及不算，@帳號照算
    [Fact] public void ChannelWideMention_ChannelTooLarge_IsIgnored()
    {
        Assert.Null(Classify(Facts(PostOf("@channel 開會"), tooLarge: true)));
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("@channel @ming 開會"), tooLarge: true)));
    }

    [Fact] public void ChannelWideMentionDecides_OnlyWhenChannelWideIsTheOnlyMatch()
    {
        Assert.True(MessageClassifier.ChannelWideMentionDecides(Facts(PostOf("@all 開會"))));
        Assert.False(MessageClassifier.ChannelWideMentionDecides(Facts(PostOf("@all @ming 開會"))));
        Assert.False(MessageClassifier.ChannelWideMentionDecides(Facts(PostOf("開會"))));
        Assert.False(MessageClassifier.ChannelWideMentionDecides(Facts(PostOf("@all 開會"), ignoreChannelMentions: "on")));
    }

    [Fact] public void ChannelWideMentionDecides_LooksAtAttachments()
    {
        var card = new PostAttachment("", "", "@here 請看", []);
        Assert.True(MessageClassifier.ChannelWideMentionDecides(Facts(PostOf("", attachments: [card]))));
    }

    [Fact] public void MentionsMe_UsesTheSameRulesAsClassify()
    {
        Assert.True(MessageClassifier.MentionsMe(Facts(PostOf("@channel 開會"))));
        Assert.False(MessageClassifier.MentionsMe(Facts(PostOf("@channel 開會"), tooLarge: true)));
        Assert.False(MessageClassifier.MentionsMe(Facts(PostOf("@channel 開會"), muted: true, ignoreChannelMentions: "default")));
    }

    [Fact] public void FollowedThreadReply_IsThreadReply() =>
        Assert.Equal(MessageCategory.ThreadReply, Classify(Facts(PostOf(rootId: "r"), following: true)));

    [Fact] public void FollowedThreadReply_SettingOff_IsIgnored() =>
        Assert.Null(Classify(Facts(PostOf(rootId: "r"), following: true, threadsOn: false)));

    [Fact] public void UnfollowedThreadReply_IsIgnored() => Assert.Null(Classify(Facts(PostOf(rootId: "r"))));

    [Fact] public void WatchedChannelRootPost_IsWatchedChannel() =>
        Assert.Equal(MessageCategory.WatchedChannel, Classify(Facts(watched: true)));

    // 設計文件第 6 節第 7 條：指定頻道只算直接發的，討論串回覆沒追蹤就不跳
    [Fact] public void WatchedChannelThreadReply_FollowsThreadRules()
    {
        Assert.Null(Classify(Facts(PostOf(rootId: "r"), watched: true)));
        Assert.Equal(MessageCategory.ThreadReply, Classify(Facts(PostOf(rootId: "r"), watched: true, following: true)));
    }

    [Fact] public void MutedChannelMention_IsIgnored() => Assert.Null(Classify(Facts(PostOf("@ming 看一下"), muted: true)));

    [Fact] public void MutedButWatchedChannel_RootPost_IsWatchedChannel() =>
        Assert.Equal(MessageCategory.WatchedChannel, Classify(Facts(muted: true, watched: true)));

    [Fact] public void MutedButWatched_FollowedThreadReply_IsThreadReply() =>
        Assert.Equal(MessageCategory.ThreadReply, Classify(Facts(PostOf(rootId: "r"), muted: true, watched: true, following: true)));

    [Fact] public void MutedButWatched_FollowedThreadReply_SettingOff_IsIgnored() =>
        Assert.Null(Classify(Facts(PostOf(rootId: "r"), muted: true, watched: true, following: true, threadsOn: false)));

    [Fact] public void MutedNotWatched_FollowedThreadReply_IsIgnored() =>
        Assert.Null(Classify(Facts(PostOf(rootId: "r"), muted: true, following: true)));

    // 網頁版靜音檢查排在頻道種類之前，私訊和群組私訊一樣不跳（筆記第 2 題）
    [Fact] public void MutedDirect_FollowsServerNotes()
    {
        Assert.Null(Classify(Facts(channelType: "D", muted: true)));
        Assert.Null(Classify(Facts(channelType: "G", muted: true)));
    }

    [Fact] public void MutedDirect_ForceNotification_IsDirect() =>
        Assert.Equal(MessageCategory.Direct, Classify(Facts(PostOf(force: true), channelType: "D", muted: true)));

    [Fact] public void MutedChannel_ForceNotification_Mention_IsMention() =>
        Assert.Equal(MessageCategory.Mention, Classify(Facts(PostOf("@ming 看一下", force: true), muted: true)));

    [Fact] public void PlainChannelMessage_IsIgnored() => Assert.Null(Classify(Facts()));
}
