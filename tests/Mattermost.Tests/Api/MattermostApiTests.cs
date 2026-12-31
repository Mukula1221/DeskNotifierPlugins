using ThreadState = DeskNotifier.Plugins.Mattermost.Api.ThreadState;
using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Tests.Api;

public class MattermostApiTests
{
    private const string Password = "pw-secret-456";
    private const string Token = "tok-secret-123";
    private static readonly Uri Address = new("https://chat.example.com");

    private static Task<IMattermostApi> ConnectAsync(FakeHttpHandler handler, string address = "https://chat.example.com") =>
        MattermostApiFactory.ConnectAsync(new Uri(address), handler, CancellationToken.None);

    private static async Task<IMattermostApi> SignedInAsync(FakeHttpHandler handler)
    {
        var api = await ConnectAsync(handler);
        await api.SignInAsync("ming", Password, CancellationToken.None);
        return api;
    }

    private static FakeHttpHandler Mattermost() => new FakeHttpHandler().WithMattermost(Token);

    [Fact]
    public async Task Connect_AddressWithTeamPath_FindsServerRoot()
    {
        var handler = Mattermost();
        using var api = await ConnectAsync(handler, "https://chat.example.com/myteam/channels/town-square");

        Assert.Equal(new Uri("https://chat.example.com/"), api.Server);
        Assert.Equal(
            ["/myteam/channels/town-square/api/v4/system/ping", "/myteam/channels/api/v4/system/ping", "/myteam/api/v4/system/ping", "/api/v4/system/ping"],
            handler.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task Connect_ServerUnderSubPath_KeepsThePath()
    {
        var handler = new FakeHttpHandler();
        handler.On("GET", "/chat/api/v4/system/ping", """{"status":"OK"}""");
        using var api = await ConnectAsync(handler, "https://example.com/chat/myteam");

        Assert.Equal(new Uri("https://example.com/chat/"), api.Server);
    }

    [Fact]
    public async Task Connect_Redirect_IsNotFollowed()
    {
        var handler = new FakeHttpHandler();
        handler.On("GET", "/api/v4/system/ping", "", HttpStatusCode.Found, "text/html", ("Location", "https://other.example.com/api/v4/system/ping"));

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync(handler));

        Assert.Equal("這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址", ex.Message);
        Assert.All(handler.Requests, r => Assert.Equal("chat.example.com", r.Uri.Host));
    }

    [Fact]
    public async Task Connect_HtmlPage_IsNotMattermost()
    {
        var handler = new FakeHttpHandler();
        foreach (var path in new[] { "/a/api/v4/system/ping", "/api/v4/system/ping" })
        {
            handler.On("GET", path, "<html></html>", contentType: "text/html");
        }

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync(handler, "https://chat.example.com/a"));

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", ex.Message);
    }

    [Fact]
    public async Task Connect_AllPathsReturn503_ReportsServerDownNotWrongAddress()
    {
        var handler = new FakeHttpHandler();
        handler.On("GET", "/api/v4/system/ping", "", HttpStatusCode.ServiceUnavailable);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync(handler));

        Assert.Equal("主機暫時無法使用（HTTP 503）", ex.Message);
    }

    [Fact]
    public async Task Connect_HttpAddress_IsRejected()
    {
        var handler = Mattermost();

        await Assert.ThrowsAsync<PluginUnreachableException>(() => ConnectAsync(handler, "http://chat.example.com"));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SignIn_Succeeds_SetsTokenAndParsesMentionSettings()
    {
        var handler = new FakeHttpHandler().WithMattermost(Token, """
            {"id":"u1","username":"ming","first_name":"小明","last_name":"王","nickname":"明",
             "notify_props":{"mention_keys":"ming, 專案 ,,x","first_name":"true","channel":"false"}}
            """);
        using var api = await ConnectAsync(handler);

        var me = await api.SignInAsync("ming", Password, CancellationToken.None);

        Assert.Equal(Token, api.Token);
        Assert.Equal(new Me("u1", "ming", "小明", "王", "明", me.Mentions), me);
        Assert.Equal(["ming", "專案", "x"], me.Mentions.Keys);
        Assert.True(me.Mentions.FirstNameCounts);
        Assert.False(me.Mentions.ChannelWideCounts);
        using var body = JsonDocument.Parse(handler.Requests.Single(r => r.Path == "/api/v4/users/login").Body);
        Assert.Equal("ming", body.RootElement.GetProperty("login_id").GetString());
        Assert.Equal(Password, body.RootElement.GetProperty("password").GetString());
    }

    [Fact]
    public async Task SignIn_WithoutNotifyProps_HasNoMentionKeys()
    {
        using var api = await SignedInAsync(Mattermost());

        var me = await api.GetMeAsync(CancellationToken.None);

        Assert.Empty(me.Mentions.Keys);
        Assert.False(me.Mentions.FirstNameCounts);
    }

    [Fact]
    public async Task SignIn_WrongPassword_ThrowsSignInOnce()
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/users/login",
            """{"id":"api.user.login.invalid_credentials_email_username","message":"輸入有效的電子郵件地址或使用者名稱與/或密碼。"}""", HttpStatusCode.Unauthorized);
        using var api = await ConnectAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => api.SignInAsync("ming", Password, CancellationToken.None));

        Assert.Equal("帳號或密碼錯誤", ex.Message);
        Assert.Single(handler.Requests, r => r.Path == "/api/v4/users/login");
    }

    [Fact]
    public async Task SignIn_Deactivated_UsesServerMessage()
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/users/login", """{"id":"api.user.login.inactive.app_error","message":"帳號已停用"}""", HttpStatusCode.Unauthorized);
        using var api = await ConnectAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => api.SignInAsync("ming", Password, CancellationToken.None));

        Assert.Equal("帳號已停用", ex.Message);
    }

    [Fact]
    public async Task SignIn_Unauthorized_WithUnreadableBody_IsWrongPassword()
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/users/login", "<html>", HttpStatusCode.Unauthorized, "text/html");
        using var api = await ConnectAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginSignInException>(() => api.SignInAsync("ming", Password, CancellationToken.None));

        Assert.Equal("帳號或密碼錯誤", ex.Message);
    }

    [Fact]
    public async Task SignIn_TooManyRequests_IsUnreachableNotWrongPassword()
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/users/login", "{}", HttpStatusCode.TooManyRequests);
        using var api = await ConnectAsync(handler);

        await Assert.ThrowsAsync<PluginUnreachableException>(() => api.SignInAsync("ming", Password, CancellationToken.None));
    }

    [Fact]
    public async Task SignIn_SendsChineseAcceptLanguage()
    {
        var handler = Mattermost();
        using var api = await SignedInAsync(handler);
        await api.GetMeAsync(CancellationToken.None);

        Assert.All(handler.Requests, r => Assert.Equal("zh-TW", r.AcceptLanguage));
    }

    [Fact]
    public async Task Calls_AfterSignIn_SendBearerToken()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me", """{"id":"u1","username":"ming"}""");
        using var api = await SignedInAsync(handler);

        await api.GetMeAsync(CancellationToken.None);

        Assert.Equal($"Bearer {Token}", handler.Requests.Last().Authorization);
        Assert.Null(handler.Requests.Single(r => r.Path == "/api/v4/users/login").Authorization);
    }

    [Fact]
    public async Task SignOut_ClearsToken()
    {
        using var api = await SignedInAsync(Mattermost());

        await api.SignOutAsync(CancellationToken.None);

        Assert.Null(api.Token);
    }

    [Fact]
    public async Task Call_Returns401_ThrowsUnauthorized()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.Unauthorized);
        using var api = await SignedInAsync(handler);

        await Assert.ThrowsAsync<MattermostUnauthorizedException>(() => api.GetMeAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Call_Returns503_IsUnreachableWithStatus()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.ServiceUnavailable);
        using var api = await SignedInAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal("主機暫時無法使用（HTTP 503）", ex.Message);
    }

    [Fact]
    public async Task Call_ConnectionFails_IsUnreachable()
    {
        var handler = Mattermost();
        handler.Throw("GET", "/api/v4/users/me", new HttpRequestException("refused", new IOException()));
        using var api = await SignedInAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", ex.Message);
    }

    [Fact]
    public async Task Call_CertificateProblem_IsReported()
    {
        var handler = Mattermost();
        handler.Throw("GET", "/api/v4/users/me", new HttpRequestException("tls", new AuthenticationException("bad cert")));
        using var api = await SignedInAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal("主機的憑證有問題", ex.Message);
    }

    [Fact]
    public async Task Call_UnknownException_IsNotTurnedIntoUnreachable()
    {
        var handler = Mattermost();
        handler.Throw("GET", "/api/v4/users/me", new InvalidOperationException("bug"));
        using var api = await SignedInAsync(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetMeAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Call_CancelledByCaller_IsNotTurnedIntoUnreachable()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me", _ => throw new TaskCanceledException());
        using var api = await SignedInAsync(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.GetMeAsync(CancellationToken.None));
    }

    [Fact]
    public async Task PostsSince_MoreThanOnePage_ReturnsAllOldestFirst()
    {
        var handler = Mattermost();
        // 第 0 頁是最新的 200 則，第 1 頁是更舊的 5 則
        handler.On("GET", "/api/v4/channels/c1/posts", request => request.Query.Contains("page=0")
            ? FakeHttpHandler.Reply(PostsPage(Enumerable.Range(6, 200).Reverse()))
            : FakeHttpHandler.Reply(PostsPage(Enumerable.Range(1, 5).Reverse())));
        using var api = await SignedInAsync(handler);

        var posts = await api.GetPostsSinceAsync("c1", 0, CancellationToken.None);

        Assert.Equal(205, posts.Count);
        Assert.Equal(posts.OrderBy(p => p.CreateAt).Select(p => p.Id), posts.Select(p => p.Id));
        Assert.Equal("p1", posts[0].Id);
        Assert.All(handler.Requests.Where(r => r.Path.EndsWith("/posts")), r => Assert.Contains("per_page=200", r.Query));
    }

    [Fact]
    public async Task PostsSince_StopsAtTheCheckpoint()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/posts", _ => FakeHttpHandler.Reply(PostsPage(Enumerable.Range(1, 200).Reverse())));
        using var api = await SignedInAsync(handler);

        var posts = await api.GetPostsSinceAsync("c1", 150_000 + 190, CancellationToken.None);

        Assert.Equal(10, posts.Count);
        Assert.Single(handler.Requests, r => r.Path.EndsWith("/posts"));
    }

    [Fact]
    public async Task PostsSince_ParsesFilesAndThreadRoot()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/posts", """
            {"order":["a"],"posts":{"a":{"id":"a","channel_id":"c1","root_id":"r","user_id":"u2","message":"hi","type":"","create_at":5,"file_ids":["f"]}}}
            """);
        using var api = await SignedInAsync(handler);

        var post = Assert.Single(await api.GetPostsSinceAsync("c1", 0, CancellationToken.None));

        Assert.Equal(new Post("a", "c1", "r", "u2", "hi", "", 5, true, false, false, "", [], []), post with { Attachments = [], Files = [] });
        Assert.Empty(post.Attachments);
    }

    [Fact]
    public async Task PostsSince_ParsesPropsFlagsAndAttachments()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/posts", """
            {"order":["a","b"],"posts":{
              "a":{"id":"a","channel_id":"c1","user_id":"u1","message":"","type":"slack_attachment","create_at":5,
                   "props":{"from_webhook":"true","force_notification":true,"addedUserId":"u9",
                            "attachments":[{"fallback":"fb","pretext":"pre","text":"txt","fields":[{"title":"t","value":"v1"},{"title":"n","value":42},{"title":"s","value":"v2"}]}]}},
              "b":{"id":"b","channel_id":"c1","user_id":"u1","message":"x","type":"","create_at":6,
                   "props":{"from_webhook":"false","force_notification":"true"}}}}
            """);
        using var api = await SignedInAsync(handler);

        var posts = await api.GetPostsSinceAsync("c1", 0, CancellationToken.None);

        var a = posts.Single(p => p.Id == "a");
        Assert.True(a.FromWebhook);
        Assert.True(a.ForceNotification);
        Assert.Equal("u9", a.AddedUserId);
        var attachment = Assert.Single(a.Attachments);
        Assert.Equal(("fb", "pre", "txt", ""), (attachment.Fallback, attachment.Pretext, attachment.Text, attachment.Title));
        Assert.Equal(["v1", "v2"], attachment.FieldValues);
        Assert.Equal([new AttachmentField("t", "v1"), new AttachmentField("s", "v2")], attachment.Fields);
        var b = posts.Single(p => p.Id == "b");
        Assert.False(b.FromWebhook);
        Assert.True(b.ForceNotification);
    }

    [Fact]
    public async Task File_IsTheOriginal_WithTheToken()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/files/f1", _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) });
        using var api = await SignedInAsync(handler);
        using var file = new MemoryStream();

        Assert.True(await api.SaveFileAsync("f1", file, CancellationToken.None));
        Assert.False(await api.SaveFileAsync("gone", file, CancellationToken.None));

        Assert.Equal([1, 2], file.ToArray());
        Assert.All(handler.Requests.TakeLast(2), r => Assert.StartsWith("Bearer ", r.Authorization, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PostsSince_ParsesFileNamesAndCardTitles()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/posts", """
            {"order":["a","b"],"posts":{
              "a":{"id":"a","channel_id":"c1","user_id":"u1","message":"","type":"","create_at":5,"file_ids":["f1","f2"],
                   "metadata":{"files":[{"id":"f1","name":"報表.xlsx","size":2048},{"id":"f2","name":"照片.png","mime_type":"image/png","has_preview_image":true},"壞掉"]},
                   "props":{"attachments":[{"title":"部署完成","fields":[{"title":"環境","value":"測試"}]}]}},
              "b":{"id":"b","channel_id":"c1","user_id":"u1","message":"x","type":"","create_at":6,"file_ids":["f3"]}}}
            """);
        using var api = await SignedInAsync(handler);

        var posts = await api.GetPostsSinceAsync("c1", 0, CancellationToken.None);

        var a = posts.Single(p => p.Id == "a");
        Assert.Equal([new PostFile("報表.xlsx", 2048) { Id = "f1" }, new PostFile("照片.png", null) { Id = "f2", MimeType = "image/png" }], a.Files);
        Assert.Equal("部署完成", Assert.Single(a.Attachments).Title);

        // 舊的主機沒有 metadata，還是知道有檔案
        var b = posts.Single(p => p.Id == "b");
        Assert.True(b.HasFiles);
        Assert.Empty(b.Files);
    }

    [Fact]
    public async Task TooLargeResponse_IsUnreachable_InChinese()
    {
        var handler = Mattermost();
        var huge = new string('a', MattermostApiFactory.MaxResponseSize + 1);
        handler.On("GET", "/api/v4/channels/c1/posts", $$"""{"order":[],"posts":{},"pad":"{{huge}}"}""");
        using var api = await SignedInAsync(handler);

        var ex = await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetPostsSinceAsync("c1", 0, CancellationToken.None));

        Assert.Equal("Mattermost 回傳的資料太大", ex.Message);
    }

    [Fact]
    public async Task MyChannels_SameDirectChannelInTwoTeams_ListedOnce()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/channels", """
            [{"id":"d1","team_id":"","type":"D","name":"a__b","display_name":"","last_post_at":9},
             {"id":"o1","team_id":"t1","type":"O","name":"town","display_name":"Town","last_post_at":3},
             {"id":"d1","team_id":"","type":"D","name":"a__b","display_name":"","last_post_at":9}]
            """);
        using var api = await SignedInAsync(handler);

        var channels = await api.GetMyChannelsAsync(CancellationToken.None);

        Assert.Equal(["d1", "o1"], channels.Select(c => c.Id));
        Assert.Equal(new Channel("o1", "t1", "O", "town", "Town", 3), channels[1]);
    }

    [Fact]
    public async Task ChannelMembers_ReadsOneJsonPerLine()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/channel_members", """
            {"channel_id":"c1","last_viewed_at":10,"notify_props":{"mark_unread":"mention","ignore_channel_mentions":"on"}}
            {"channel_id":"c2","last_viewed_at":20,"notify_props":{"mark_unread":"all"}}
            """);
        using var api = await SignedInAsync(handler);

        var members = await api.GetMyChannelMembersAsync(CancellationToken.None);

        Assert.Equal([new ChannelMember("c1", 10, true, "on"), new ChannelMember("c2", 20, false, "")], members);
        Assert.Contains("page=-1", handler.Requests.Last().Query);
    }

    [Fact]
    public async Task ChannelMembers_AlsoReadsOneArray()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/channel_members", """[{"channel_id":"c1","last_viewed_at":10,"notify_props":{"mark_unread":"all","ignore_channel_mentions":"default"}}]""");
        using var api = await SignedInAsync(handler);

        Assert.Equal([new ChannelMember("c1", 10, false, "default")], await api.GetMyChannelMembersAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Teams_AndUser_AreParsed()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/teams", """[{"id":"t1","name":"team-a","display_name":"團隊甲"}]""");
        handler.On("GET", "/api/v4/users/u2", """{"id":"u2","username":"hua","first_name":"","last_name":"","nickname":"華"}""");
        using var api = await SignedInAsync(handler);

        Assert.Equal([new Team("t1", "team-a", "團隊甲")], await api.GetTeamsAsync(CancellationToken.None));
        Assert.Equal(new User("u2", "hua", "", "", "華"), await api.GetUserAsync("u2", CancellationToken.None));
    }

    [Fact]
    public async Task User_NotFound_IsNull()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/u404", "{}", HttpStatusCode.NotFound);
        using var api = await SignedInAsync(handler);

        Assert.Null(await api.GetUserAsync("u404", CancellationToken.None));
    }

    [Fact]
    public async Task User_ServerDown_Throws()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/u2", "{}", HttpStatusCode.ServiceUnavailable);
        using var api = await SignedInAsync(handler);

        await Assert.ThrowsAsync<PluginUnreachableException>(() => api.GetUserAsync("u2", CancellationToken.None));
    }

    [Fact]
    public async Task Thread_Following_ReturnsLastViewedAt()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/teams/t1/threads/r1", """{"id":"r1","last_viewed_at":77}""");
        using var api = await SignedInAsync(handler);

        Assert.Equal(new ThreadState("r1", true, 77), await api.GetThreadAsync("t1", "r1", CancellationToken.None));
    }

    [Fact]
    public async Task Thread_NotFollowing_IsNull()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/teams/t1/threads/r1", "{}", HttpStatusCode.NotFound);
        using var api = await SignedInAsync(handler);

        Assert.Null(await api.GetThreadAsync("t1", "r1", CancellationToken.None));
    }

    // 已經不在那個頻道時主機可能回 403，當成查不到，讓呼叫端改看頻道
    [Fact]
    public async Task Thread_Forbidden_IsNull()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/users/me/teams/t1/threads/r1", "{}", HttpStatusCode.Forbidden);
        using var api = await SignedInAsync(handler);

        Assert.Null(await api.GetThreadAsync("t1", "r1", CancellationToken.None));
    }

    [Theory]
    [InlineData("always_on", null, true)]
    [InlineData("disabled", null, false)]
    [InlineData("default_on", null, true)]
    [InlineData("default_off", null, false)]
    [InlineData("default_on", "off", false)]
    [InlineData("default_off", "on", true)]
    [InlineData(null, null, false)]
    public async Task CollapsedThreads_FollowsServerSettingThenUserPreference(string? server, string? preference, bool expected)
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/config/client", server is null ? "{}" : $$"""{"CollapsedThreads":"{{server}}"}""");
        handler.On("GET", "/api/v4/users/me/preferences/display_settings/name/collapsed_reply_threads",
            preference is null ? "{}" : $$"""{"value":"{{preference}}"}""", preference is null ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        using var api = await SignedInAsync(handler);

        Assert.Equal(expected, await api.IsCollapsedThreadsOnAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CollapsedThreads_AlwaysOn_DoesNotAskForPreference()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/config/client", """{"CollapsedThreads":"always_on"}""");
        using var api = await SignedInAsync(handler);

        await api.IsCollapsedThreadsOnAsync(CancellationToken.None);

        Assert.DoesNotContain(handler.Requests, r => r.Path.Contains("preferences"));
    }

    [Fact]
    public async Task ChannelMemberCount_ReadsStats()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/stats", """{"channel_id":"c1","member_count":1200,"guest_count":0,"pinnedpost_count":0}""");
        using var api = await SignedInAsync(handler);

        Assert.Equal(1200, await api.GetChannelMemberCountAsync("c1", CancellationToken.None));
    }

    [Fact]
    public async Task ChannelMemberCount_Unauthorized_Throws()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/stats", "{}", HttpStatusCode.Unauthorized);
        using var api = await SignedInAsync(handler);

        await Assert.ThrowsAsync<MattermostUnauthorizedException>(() => api.GetChannelMemberCountAsync("c1", CancellationToken.None));
    }

    [Fact]
    public async Task ThreadPosts_FollowOrder()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/posts/r1/thread", """
            {"order":["p2","r1"],"posts":{
              "r1":{"id":"r1","channel_id":"c1","root_id":"","user_id":"me","message":"m","type":"","create_at":1},
              "p2":{"id":"p2","channel_id":"c1","root_id":"r1","user_id":"u2","message":"m","type":"","create_at":2}}}
            """);
        using var api = await SignedInAsync(handler);

        var posts = await api.GetThreadPostsAsync("r1", CancellationToken.None);

        Assert.Equal(["r1", "p2"], posts.Select(p => p.Id));
        Assert.Equal(["me", "u2"], posts.Select(p => p.UserId));
    }

    [Fact]
    public async Task Post_IsReadById_MissingIsNull()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/posts/p1", """{"id":"p1","channel_id":"c1","root_id":"r1","user_id":"u2","message":"hi","type":"","create_at":5}""");
        using var api = await SignedInAsync(handler);

        var post = await api.GetPostAsync("p1", CancellationToken.None);

        Assert.Equal(("p1", "c1", "r1", 5L), (post!.Id, post.ChannelId, post.RootId, post.CreateAt));
        Assert.Null(await api.GetPostAsync("gone", CancellationToken.None));
    }

    [Fact]
    public async Task MyChannelMember_IsReadById_MissingIsNull()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/members/me", """{"channel_id":"c1","last_viewed_at":77,"notify_props":{}}""");
        using var api = await SignedInAsync(handler);

        Assert.Equal(77, (await api.GetMyChannelMemberAsync("c1", CancellationToken.None))!.LastViewedAt);
        Assert.Null(await api.GetMyChannelMemberAsync("c2", CancellationToken.None));
    }

    [Fact]
    public async Task PostAfter_AsksForTheOneRightAfter()
    {
        var handler = Mattermost();
        handler.On("GET", "/api/v4/channels/c1/posts", request => FakeHttpHandler.Reply(request.Query.Contains("after=p1")
            ? """{"order":["p2"],"posts":{"p2":{"id":"p2","channel_id":"c1","create_at":9}}}"""
            : """{"order":[],"posts":{}}"""));
        using var api = await SignedInAsync(handler);

        Assert.Equal("p2", (await api.GetPostAfterAsync("c1", "p1", true, CancellationToken.None))?.Id);
        Assert.Null(await api.GetPostAfterAsync("c1", "p2", false, CancellationToken.None));
        Assert.Equal(
            ["?after=p1&per_page=1&collapsedThreads=true", "?after=p2&per_page=1&collapsedThreads=false"],
            handler.Requests.Where(r => r.Path == "/api/v4/channels/c1/posts").Select(r => r.Query));
    }

    // 和網頁一樣說自己支援收合回覆
    [Fact]
    public async Task ReadChanges_UseTheDocumentedAddresses()
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/channels/members/me/view", """{"status":"OK"}""");
        handler.On("POST", "/api/v4/users/me/posts/p1/set_unread", "{}");
        handler.On("PUT", "/api/v4/users/me/teams/t1/threads/r1/read/5", "{}");
        handler.On("POST", "/api/v4/users/me/teams/t1/threads/r1/set_unread/p1", "{}");
        using var api = await SignedInAsync(handler);

        Assert.True(await api.ViewChannelAsync("c1", CancellationToken.None));
        Assert.True(await api.SetPostUnreadAsync("p1", CancellationToken.None));
        Assert.True(await api.SetThreadReadAsync("t1", "r1", 5, CancellationToken.None));
        Assert.True(await api.SetThreadUnreadAsync("t1", "r1", "p1", CancellationToken.None));

        using var view = JsonDocument.Parse(handler.Requests.Single(r => r.Path == "/api/v4/channels/members/me/view").Body);
        Assert.Equal("c1", view.RootElement.GetProperty("channel_id").GetString());
        Assert.True(view.RootElement.GetProperty("collapsed_threads_supported").GetBoolean());
        using var unread = JsonDocument.Parse(handler.Requests.Single(r => r.Path == "/api/v4/users/me/posts/p1/set_unread").Body);
        Assert.True(unread.RootElement.GetProperty("collapsed_threads_supported").GetBoolean());
    }

    // 訊息被刪掉、已經不在那個頻道：回傳 false，呼叫端寫 log、略過
    [Theory, InlineData(HttpStatusCode.NotFound), InlineData(HttpStatusCode.Forbidden)]
    public async Task ReadChanges_MissingOrForbidden_IsFalse(HttpStatusCode status)
    {
        var handler = Mattermost();
        handler.On("POST", "/api/v4/channels/members/me/view", "{}", status);
        handler.On("POST", "/api/v4/users/me/posts/p1/set_unread", "{}", status);
        handler.On("PUT", "/api/v4/users/me/teams/t1/threads/r1/read/5", "{}", status);
        handler.On("POST", "/api/v4/users/me/teams/t1/threads/r1/set_unread/p1", "{}", status);
        using var api = await SignedInAsync(handler);

        Assert.False(await api.ViewChannelAsync("c1", CancellationToken.None));
        Assert.False(await api.SetPostUnreadAsync("p1", CancellationToken.None));
        Assert.False(await api.SetThreadReadAsync("t1", "r1", 5, CancellationToken.None));
        Assert.False(await api.SetThreadUnreadAsync("t1", "r1", "p1", CancellationToken.None));
    }

    [Fact]
    public async Task Errors_NeverContainPasswordOrToken()
    {
        var failures = new List<Func<Task>>();

        void SignInFails(string body, HttpStatusCode code) => failures.Add(async () =>
        {
            var handler = Mattermost();
            handler.On("POST", "/api/v4/users/login", body, code);
            using var api = await ConnectAsync(handler);
            await api.SignInAsync("ming", Password, CancellationToken.None);
        });

        void CallFails(Action<FakeHttpHandler> configure, Func<IMattermostApi, Task> call) => failures.Add(async () =>
        {
            var handler = Mattermost();
            configure(handler);
            using var api = await SignedInAsync(handler);
            await call(api);
        });

        SignInFails("""{"id":"api.user.login.invalid_credentials_email_username","message":"錯誤"}""", HttpStatusCode.Unauthorized);
        SignInFails("""{"id":"api.user.login.inactive.app_error","message":"帳號已停用"}""", HttpStatusCode.Unauthorized);
        SignInFails("<html>", HttpStatusCode.Unauthorized);
        SignInFails("{}", HttpStatusCode.TooManyRequests);
        SignInFails("{}", HttpStatusCode.ServiceUnavailable);
        SignInFails("{}", HttpStatusCode.Forbidden);
        failures.Add(async () =>
        {
            var handler = Mattermost();
            handler.On("POST", "/api/v4/users/login", """{"id":"u1"}""");
            using var api = await ConnectAsync(handler);
            await api.SignInAsync("ming", Password, CancellationToken.None);
        });
        CallFails(h => h.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.Unauthorized), a => a.GetMeAsync(CancellationToken.None));
        CallFails(h => h.On("GET", "/api/v4/users/me", "{}", HttpStatusCode.BadGateway), a => a.GetMeAsync(CancellationToken.None));
        CallFails(h => h.Throw("GET", "/api/v4/users/me", new HttpRequestException("x", new IOException())), a => a.GetMeAsync(CancellationToken.None));
        CallFails(h => h.Throw("GET", "/api/v4/users/me", new HttpRequestException("x", new AuthenticationException())), a => a.GetMeAsync(CancellationToken.None));
        CallFails(h => h.Throw("GET", "/api/v4/users/me", new TaskCanceledException("t", new TimeoutException())), a => a.GetMeAsync(CancellationToken.None));
        CallFails(h => h.On("GET", "/api/v4/users/me/channels", "{}", HttpStatusCode.NotFound), a => a.GetMyChannelsAsync(CancellationToken.None));
        failures.Add(() => ConnectAsync(new FakeHttpHandler(), "http://chat.example.com"));
        failures.Add(() => ConnectAsync(new FakeHttpHandler()));
        failures.Add(() =>
        {
            var handler = new FakeHttpHandler();
            handler.On("GET", "/api/v4/system/ping", "", HttpStatusCode.Found, "text/html", ("Location", "https://other.example.com/"));
            return ConnectAsync(handler);
        });
        failures.Add(() =>
        {
            var handler = new FakeHttpHandler();
            handler.Throw("GET", "/api/v4/system/ping", new HttpRequestException("x", new IOException()));
            return ConnectAsync(handler);
        });

        foreach (var failure in failures)
        {
            var ex = await Record.ExceptionAsync(failure);
            Assert.NotNull(ex);
            var text = ex.ToString();
            Assert.DoesNotContain(Password, text);
            Assert.DoesNotContain(Token, text);
        }
    }

    private static string PostsPage(IEnumerable<int> numbers)
    {
        var list = numbers.ToList();
        var order = string.Join(",", list.Select(n => $"\"p{n}\""));
        var posts = string.Join(",", list.Select(n => $$"""
            "p{{n}}":{"id":"p{{n}}","channel_id":"c1","root_id":"","user_id":"u2","message":"m","type":"","create_at":{{150_000 + n}},"file_ids":[]}
            """));
        return "{\"order\":[" + order + "],\"posts\":{" + posts + "}}";
    }
}
