using System.Text.Json;
using DeskNotifier.Plugins.Mattermost.Events;

namespace DeskNotifier.Plugins.Mattermost.Tests.Events;

public class ServerEventParserTests
{
    private const string Me = "uuuuuuuuuuuuuuuuuuuuuuuuuu";

    // post、mentions 這些欄位的值是「包 JSON 的字串」，用序列化產生才不會手寫跳脫錯
    private static string Wrap(object value) => JsonSerializer.Serialize(JsonSerializer.Serialize(value));

    private static string PostedJson(object post, string extraData = "") => $$"""
        {"event":"posted","data":{"channel_type":"O","channel_display_name":"測試環境","channel_name":"test-env","sender_name":"@ming","team_id":"tttttttttttttttttttttttttt","post":{{Wrap(post)}}{{extraData}}},
         "broadcast":{"channel_id":"cccccccccccccccccccccccccc","team_id":"","user_id":""},"seq":21}
        """;

    private static object PostBody(object? file = null) => new Dictionary<string, object?>
    {
        ["id"] = "pppppppppppppppppppppppppp", ["create_at"] = 1765100000000, ["user_id"] = "ssssssssssssssssssssssssss",
        ["channel_id"] = "cccccccccccccccccccccccccc", ["root_id"] = "", ["message"] = "@hua 請看一下", ["type"] = "", ["props"] = new { },
        ["file_ids"] = file,
    };

    [Fact]
    public void Posted_ReadsPostMentionsAndFollowers()
    {
        var json = PostedJson(PostBody(), $",\"mentions\":{Wrap(new[] { Me })},\"followers\":{Wrap(new[] { Me })}");

        var posted = Assert.IsType<Posted>(ServerEventParser.Parse(json));

        Assert.Equal("pppppppppppppppppppppppppp", posted.Post.Id);
        Assert.Equal("cccccccccccccccccccccccccc", posted.Post.ChannelId);
        Assert.Equal("@hua 請看一下", posted.Post.Message);
        Assert.Equal(1765100000000, posted.Post.CreateAt);
        Assert.Equal("O", posted.ChannelType);
        Assert.Equal("tttttttttttttttttttttttttt", posted.TeamId);
        Assert.Equal("測試環境", posted.ChannelDisplayName);
        Assert.Equal("@ming", posted.SenderName);
        Assert.Equal([Me], posted.Mentions);
        Assert.Equal([Me], posted.Followers);
    }

    [Fact]
    public void Posted_WithoutMentionsOrFollowers_GivesEmptyLists()
    {
        var posted = Assert.IsType<Posted>(ServerEventParser.Parse(PostedJson(PostBody())));

        Assert.Empty(posted.Mentions);
        Assert.Empty(posted.Followers);
    }

    [Fact]
    public void Posted_FileOnly_HasFiles()
    {
        var body = (Dictionary<string, object?>)PostBody(new[] { "ffffffffffffffffffffffffff" });
        body["message"] = "";

        var posted = Assert.IsType<Posted>(ServerEventParser.Parse(PostedJson(body, ",\"otherFile\":\"true\"")));

        Assert.True(posted.Post.HasFiles);
        Assert.Equal("", posted.Post.Message);
    }

    [Fact]
    public void Posted_ReusesPostProps()
    {
        var body = (Dictionary<string, object?>)PostBody();
        body["props"] = new { from_webhook = "true", force_notification = true };

        var posted = Assert.IsType<Posted>(ServerEventParser.Parse(PostedJson(body)));

        Assert.True(posted.Post.FromWebhook);
        Assert.True(posted.Post.ForceNotification);
    }

    [Fact]
    public void ChannelsViewed_ReadsChannelTimes()
    {
        var json = """{"event":"multiple_channels_viewed","data":{"channel_times":{"c1":1765100000000,"c2":1765100005000}},"broadcast":{"user_id":"u1"},"seq":3}""";

        var viewed = Assert.IsType<ChannelsViewed>(ServerEventParser.Parse(json));

        Assert.Equal(2, viewed.ChannelTimes.Count);
        Assert.Equal(1765100000000, viewed.ChannelTimes["c1"]);
        Assert.Equal(1765100005000, viewed.ChannelTimes["c2"]);
    }

    [Fact]
    public void ThreadViewed_ReadsRootIdAndTimestamp()
    {
        var json = """
            {"event":"thread_read_changed","data":{"thread_id":"rrrrrrrrrrrrrrrrrrrrrrrrrr","timestamp":1765100000000,"unread_mentions":0,"unread_replies":0,"previous_unread_mentions":1,"previous_unread_replies":2,"channel_id":"cccccccccccccccccccccccccc"},
             "broadcast":{"user_id":"uuuuuuuuuuuuuuuuuuuuuuuuuu","team_id":"tttttttttttttttttttttttttt","channel_id":""},"seq":30}
            """;

        var viewed = Assert.IsType<ThreadViewed>(ServerEventParser.Parse(json));

        Assert.Equal("rrrrrrrrrrrrrrrrrrrrrrrrrr", viewed.RootId);
        Assert.Equal(1765100000000, viewed.Timestamp);
    }

    [Fact]
    public void AllThreadsViewed_TeamScope_ReadsTeamAndTimestamp()
    {
        var json = """{"event":"thread_read_changed","data":{"timestamp":1765100000000},"broadcast":{"user_id":"u1","team_id":"t1","channel_id":""},"seq":31}""";

        var viewed = Assert.IsType<AllThreadsViewed>(ServerEventParser.Parse(json));

        Assert.Equal("t1", viewed.TeamId);
        Assert.Equal("", viewed.ChannelId);
        Assert.Equal(1765100000000, viewed.Timestamp);
    }

    [Fact]
    public void AllThreadsViewed_ChannelScope_ReadsChannel()
    {
        var json = """{"event":"thread_read_changed","data":{"timestamp":1765100000000},"broadcast":{"user_id":"u1","team_id":"t1","channel_id":"c1"},"seq":32}""";

        var viewed = Assert.IsType<AllThreadsViewed>(ServerEventParser.Parse(json));

        Assert.Equal("c1", viewed.ChannelId);
        Assert.Equal(1765100000000, viewed.Timestamp);
    }

    [Fact]
    public void AllThreadsViewed_EmptyData_HasNullTimestamp()
    {
        var json = """{"event":"thread_read_changed","data":{},"broadcast":{"user_id":"u1","team_id":"t1"},"seq":33}""";

        var viewed = Assert.IsType<AllThreadsViewed>(ServerEventParser.Parse(json));

        Assert.Equal("t1", viewed.TeamId);
        Assert.Equal("", viewed.ChannelId);
        Assert.Null(viewed.Timestamp);
    }

    [Fact]
    public void PostDeleted_ReadsPostIdAndRootId()
    {
        var reply = new { id = "p2", root_id = "p1", channel_id = "c1" };
        var json = $$"""{"event":"post_deleted","data":{"post":{{Wrap(reply)}}},"broadcast":{"channel_id":"c1"},"seq":40}""";

        var deleted = Assert.IsType<PostDeleted>(ServerEventParser.Parse(json));

        Assert.Equal("p2", deleted.PostId);
        Assert.Equal("p1", deleted.RootId);
    }

    [Fact]
    public void PostDeleted_ThreadRoot_HasEmptyRootId()
    {
        var root = new { id = "p1", root_id = "", channel_id = "c1" };
        var json = $$"""{"event":"post_deleted","data":{"post":{{Wrap(root)}},"delete_by":"u9"},"broadcast":{"channel_id":"c1"},"seq":41}""";

        var deleted = Assert.IsType<PostDeleted>(ServerEventParser.Parse(json));

        Assert.Equal("p1", deleted.PostId);
        Assert.Equal("", deleted.RootId);
    }

    [Fact]
    public void SettingsEvents_AreSettingsChanged()
    {
        var withoutUser = new[]
        {
            $$"""{"event":"channel_member_updated","data":{"channelMember":{{Wrap(new { channel_id = "c1" })}}},"seq":50}""",
            $$"""{"event":"preferences_changed","data":{"preferences":{{Wrap(new[] { new { category = "display_settings", name = "collapsed_reply_threads" } })}}},"seq":51}""",
            $$"""{"event":"preferences_deleted","data":{"preferences":{{Wrap(new[] { new { category = "display_settings", name = "collapsed_reply_threads" } })}}},"seq":52}""",
            """{"event":"config_changed","data":{"config":{"CollapsedThreads":"default_on"}},"seq":53}""",
        };
        foreach (var json in withoutUser)
        {
            var changed = Assert.IsType<SettingsChanged>(ServerEventParser.Parse(json));
            Assert.Null(changed.UserId);
        }

        var userUpdated = """{"event":"user_updated","data":{"user":{"id":"uuuuuuuuuuuuuuuuuuuuuuuuuu","notify_props":{"channel":"true"}}},"seq":54}""";
        var own = Assert.IsType<SettingsChanged>(ServerEventParser.Parse(userUpdated));
        Assert.Equal("uuuuuuuuuuuuuuuuuuuuuuuuuu", own.UserId);
    }

    [Fact]
    public void Hello_IsHello() =>
        Assert.IsType<Hello>(ServerEventParser.Parse("""{"event":"hello","data":{"server_version":"11.9.1"},"broadcast":{},"seq":0}"""));

    [Theory]
    [InlineData("""{"event":"typing","data":{"parent_id":"","user_id":"u1"},"seq":60}""")]
    [InlineData("""{"event":"status_change","data":{"status":"away","user_id":"u1"},"seq":61}""")]
    [InlineData("""{"event":"post_edited","data":{"post":"{}"},"seq":62}""")]
    [InlineData("""{"event":"reaction_added","data":{"reaction":"{}"},"seq":63}""")]
    [InlineData("""{"event":"thread_follow_changed","data":{"thread_id":"r1","state":true,"reply_count":1},"seq":64}""")]
    [InlineData("""{"status":"OK","seq_reply":1}""")]
    public void UnknownEvent_IsNull(string json) => Assert.Null(ServerEventParser.Parse(json));

    [Fact]
    public void AuthenticationFailedResponse_IsUnauthorized() =>
        Assert.IsType<Unauthorized>(ServerEventParser.Parse("""{"status":"FAIL","seq_reply":1,"error":{"id":"api.web_socket_router.bad_auth.app_error","message":"x","status_code":401}}"""));

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("[1,2]")]
    public void BrokenJson_Throws(string json) => Assert.Throws<InvalidDataException>(() => ServerEventParser.Parse(json));

    [Fact]
    public void BrokenInnerPostJson_Throws()
    {
        var json = """{"event":"posted","data":{"channel_type":"O","post":"{broken"},"seq":1}""";

        Assert.Throws<InvalidDataException>(() => ServerEventParser.Parse(json));
    }

    [Fact]
    public void BrokenJson_ExceptionMessage_DoesNotLeakContent()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ServerEventParser.Parse("""{"event":"posted","data":{"post":"{secret-message"}}"""));

        Assert.DoesNotContain("secret-message", ex.Message);
    }
}
