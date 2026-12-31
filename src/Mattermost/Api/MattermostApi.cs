using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Api;

internal static class MattermostApiFactory
{
    /// <summary>REST 回應最大幾個 bytes。</summary>
    public const int MaxResponseSize = 16 * 1024 * 1024;

    /// <summary>
    /// 使用者常貼瀏覽器的網址，後面帶團隊名稱，所以從最長的路徑往回試，找到回應 ping 的那一層。
    /// <paramref name="handler"/> 要自己設 <c>AllowAutoRedirect = false</c>，不然密碼會被送到使用者沒填過的網址。
    /// </summary>
    public static async Task<IMattermostApi> ConnectAsync(Uri address, HttpMessageHandler handler, CancellationToken ct)
    {
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            handler.Dispose();
            throw new PluginUnreachableException("只接受 https 網址");
        }

        // 補漏一頁最多 200 則，每則最多約 50 KB，最壞約 10 MB
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxResponseSize };
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-TW");
        try
        {
            return new MattermostApi(http, await FindServerAsync(http, address, ct));
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    private static async Task<Uri> FindServerAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        var isRedirected = false;
        int? serverError = null;
        var segments = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var count = segments.Length; count >= 0; count--)
        {
            var path = string.Concat(segments.Take(count).Select(s => s + "/"));
            var candidate = new Uri($"{address.GetLeftPart(UriPartial.Authority)}/{path}");
            var reply = await MattermostApi.SendRawAsync(http, HttpMethod.Get, new Uri(candidate, "api/v4/system/ping"), null, null, ct);
            isRedirected |= (int)reply.Status is >= 300 and < 400;
            if ((int)reply.Status >= 500)
            {
                serverError = (int)reply.Status;
            }

            if (IsPingReply(reply))
            {
                return candidate;
            }
        }

        throw new PluginUnreachableException(
            isRedirected ? "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址"
            : serverError is { } code ? MattermostErrors.ServerDown(code)
            : Reasons.CannotConnect);
    }

    // 路徑不對時，Mattermost 也會回 200，但內容是網頁
    private static bool IsPingReply(MattermostApi.Reply reply)
    {
        if (reply.Status != HttpStatusCode.OK || reply.ContentType != "application/json")
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(reply.Body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("status", out var value)
                && value.ValueEquals("OK");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal sealed class MattermostApi(HttpClient http, Uri server) : IMattermostApi
{
    private const int PageSize = 200;

    public Uri Server { get; } = server;

    public string? Token { get; set; }

    public void Dispose() => http.Dispose();

    public async Task<Me> SignInAsync(string account, string password, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { login_id = account, password });
        var reply = await SendAsync(HttpMethod.Post, "api/v4/users/login", body, authorized: false, ct);
        if (reply.Status == HttpStatusCode.Unauthorized)
        {
            throw new PluginSignInException(FindSignInReason(reply.Body));
        }

        Ensure(reply);
        // 登入成功卻沒有 Token 標頭，不是 Mattermost 會有的回應
        if (!reply.Headers.TryGetValues("Token", out var tokens))
        {
            throw new PluginUnreachableException(Reasons.CannotConnect);
        }

        Token = tokens.Single();
        return ParseMe(reply.Body);
    }

    public async Task<Me> GetMeAsync(CancellationToken ct) => ParseMe(await GetOkAsync("api/v4/users/me", ct));

    public async Task SignOutAsync(CancellationToken ct)
    {
        Ensure(await SendAsync(HttpMethod.Post, "api/v4/users/logout", null, authorized: true, ct));
        Token = null;
    }

    public async Task<IReadOnlyList<Team>> GetTeamsAsync(CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await GetOkAsync("api/v4/users/me/teams", ct));
        return [.. doc.RootElement.EnumerateArray().Select(t => new Team(Str(t, "id"), Str(t, "name"), Str(t, "display_name")))];
    }

    public async Task<IReadOnlyList<Channel>> GetMyChannelsAsync(CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await GetOkAsync("api/v4/users/me/channels", ct));
        // 同一個私訊在每個團隊都會看到，所以用識別碼去重
        return [.. doc.RootElement.EnumerateArray()
            .Select(c => new Channel(Str(c, "id"), Str(c, "team_id"), Str(c, "type"), Str(c, "name"), Str(c, "display_name"), Long(c, "last_post_at")))
            .DistinctBy(c => c.Id)];
    }

    public async Task<IReadOnlyList<ChannelMember>> GetMyChannelMembersAsync(CancellationToken ct)
    {
        // page=-1 一次回傳全部。筆記寫的是一行一個 JSON，整份是一個陣列的格式也接受
        var text = await GetOkAsync("api/v4/users/me/channel_members?page=-1", ct);
        var members = new List<ChannelMember>();
        if (text.TrimStart().StartsWith('['))
        {
            using var doc = JsonDocument.Parse(text);
            members.AddRange(doc.RootElement.EnumerateArray().Select(ParseMember));
        }
        else
        {
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line);
                members.Add(ParseMember(doc.RootElement));
            }
        }

        return members;
    }

    public async Task<IReadOnlyList<Post>> GetPostsSinceAsync(string channelId, long sinceMs, CancellationToken ct)
    {
        // 不用 ?since=：它篩的是更新時間，會撈到被編輯或被按表情符號的舊訊息，而且最多 1000 則、沒有排序
        var posts = new Dictionary<string, Post>();
        for (var page = 0; ; page++)
        {
            var path = $"api/v4/channels/{Uri.EscapeDataString(channelId)}/posts?page={page}&per_page={PageSize}";
            using var doc = JsonDocument.Parse(await GetOkAsync(path, ct));
            if (!doc.RootElement.TryGetProperty("order", out var order) || order.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var reachedOld = false;
            var count = 0;
            foreach (var id in order.EnumerateArray().Select(o => o.GetString()!))
            {
                count++;
                // 逐則照 order 走：posts 裡還有這頁回覆的討論串第一則，可能比這一頁舊
                var post = ParsePost(doc.RootElement.GetProperty("posts").GetProperty(id));
                if (post.CreateAt <= sinceMs)
                {
                    reachedOld = true;
                }
                else
                {
                    // 查的期間有新訊息進來，下一頁會有重複的，所以用識別碼去重
                    posts[post.Id] = post;
                }
            }

            if (reachedOld || count < PageSize)
            {
                break;
            }
        }

        return [.. posts.Values.OrderBy(p => p.CreateAt).ThenBy(p => p.Id, StringComparer.Ordinal)];
    }

    public async Task<User?> GetUserAsync(string userId, CancellationToken ct)
    {
        var reply = await SendAsync(HttpMethod.Get, $"api/v4/users/{Uri.EscapeDataString(userId)}", null, authorized: true, ct);
        if (reply.Status == HttpStatusCode.NotFound)
        {
            return null;
        }

        Ensure(reply);
        using var doc = JsonDocument.Parse(reply.Body);
        var user = doc.RootElement;
        return new User(Str(user, "id"), Str(user, "username"), Str(user, "first_name"), Str(user, "last_name"), Str(user, "nickname"));
    }

    public async Task<ThreadState?> GetThreadAsync(string teamId, string rootId, CancellationToken ct)
    {
        var path = $"api/v4/users/me/teams/{Uri.EscapeDataString(teamId)}/threads/{Uri.EscapeDataString(rootId)}";
        var reply = await SendAsync(HttpMethod.Get, path, null, authorized: true, ct);
        // 已經不在那個頻道時可能回 403（未查證），和沒追蹤一樣當成查不到，呼叫端會改看頻道
        if (reply.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            return null;
        }

        Ensure(reply);
        using var doc = JsonDocument.Parse(reply.Body);
        // 回應沒有「是否追蹤」的欄位，回 200 就是追蹤中
        return new ThreadState(rootId, true, Long(doc.RootElement, "last_viewed_at"));
    }

    public async Task<IReadOnlyList<Post>> GetThreadPostsAsync(string rootId, CancellationToken ct)
    {
        // 不帶 perPage 時主機回傳整個討論串：api4/post.go 的 getPostThread 預設 perPage 是 0，store 層 PerPage == 0 不加 LIMIT（11.9.1）
        using var doc = JsonDocument.Parse(await GetOkAsync($"api/v4/posts/{Uri.EscapeDataString(rootId)}/thread", ct));
        if (!doc.RootElement.TryGetProperty("order", out var order) || order.ValueKind != JsonValueKind.Array
            || !doc.RootElement.TryGetProperty("posts", out var posts) || posts.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return [.. order.EnumerateArray()
            .Select(o => o.GetString())
            .Where(id => id is not null && posts.TryGetProperty(id, out _))
            .Select(id => ParsePost(posts.GetProperty(id!)))
            .OrderBy(p => p.CreateAt)
            .ThenBy(p => p.Id, StringComparer.Ordinal)];
    }

    public async Task<int> GetChannelMemberCountAsync(string channelId, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await GetOkAsync($"api/v4/channels/{Uri.EscapeDataString(channelId)}/stats", ct));
        return (int)Long(doc.RootElement, "member_count");
    }

    public async Task<bool> IsCollapsedThreadsOnAsync(CancellationToken ct)
    {
        // format=old 是 probe 在真的主機上用過的寫法
        using var config = JsonDocument.Parse(await GetOkAsync("api/v4/config/client?format=old", ct));
        var setting = Str(config.RootElement, "CollapsedThreads");
        if (setting == "always_on")
        {
            return true;
        }

        // "disabled"，或舊版主機沒有這個設定
        if (setting is not ("default_on" or "default_off"))
        {
            return false;
        }

        var reply = await SendAsync(HttpMethod.Get, "api/v4/users/me/preferences/display_settings/name/collapsed_reply_threads", null, authorized: true, ct);
        // 沒設過偏好時主機回錯誤，筆記沒查到狀態碼，所以 401 以外的 4xx 都當成沒有這筆偏好
        if ((int)reply.Status is >= 400 and < 500 && reply.Status != HttpStatusCode.Unauthorized)
        {
            return setting == "default_on";
        }

        Ensure(reply);
        using var preference = JsonDocument.Parse(reply.Body);
        return Str(preference.RootElement, "value") == "on";
    }

    internal static async Task<Reply> SendRawAsync(HttpClient http, HttpMethod method, Uri uri, string? json, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return new Reply(response.StatusCode, response.Content.Headers.ContentType?.MediaType, body, response.Headers);
        }
        catch (Exception ex) when (MattermostErrors.Describe(ex) is { } reason)
        {
            throw new PluginUnreachableException(reason, ex);
        }
    }

    public async Task<Post?> GetPostAsync(string postId, CancellationToken ct)
    {
        var reply = await SendAsync(HttpMethod.Get, $"api/v4/posts/{Uri.EscapeDataString(postId)}", null, authorized: true, ct);
        if (IsMissing(reply)) return null;

        Ensure(reply);
        using var doc = JsonDocument.Parse(reply.Body);
        return ParsePost(doc.RootElement);
    }

    public Task<bool> SaveFileAsync(string fileId, Stream destination, CancellationToken ct) => Downloads.SaveAsync(
        http, new Uri(Server, $"api/v4/files/{Uri.EscapeDataString(fileId)}"),
        request => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token), destination, ct);

    public async Task<ChannelMember?> GetMyChannelMemberAsync(string channelId, CancellationToken ct)
    {
        var reply = await SendAsync(HttpMethod.Get, $"api/v4/channels/{Uri.EscapeDataString(channelId)}/members/me", null, authorized: true, ct);
        if (IsMissing(reply)) return null;

        Ensure(reply);
        using var doc = JsonDocument.Parse(reply.Body);
        return ParseMember(doc.RootElement);
    }

    public async Task<Post?> GetPostAfterAsync(string channelId, string postId, bool collapsedThreads, CancellationToken ct)
    {
        // after 由舊到新取，per_page=1 就是緊接在後面的那則（未查證）
        var path = $"api/v4/channels/{Uri.EscapeDataString(channelId)}/posts?after={Uri.EscapeDataString(postId)}&per_page=1&collapsedThreads={(collapsedThreads ? "true" : "false")}";
        using var doc = JsonDocument.Parse(await GetOkAsync(path, ct));
        if (!doc.RootElement.TryGetProperty("order", out var order) || order.ValueKind != JsonValueKind.Array || order.GetArrayLength() == 0)
        {
            return null;
        }

        // posts 裡還有回覆的討論串第一則，要照 order 拿
        return ParsePost(doc.RootElement.GetProperty("posts").GetProperty(order[0].GetString()!));
    }

    // 和網頁一樣說自己支援收合回覆。沒說的話，主機會把這個頻道的討論串也一起標成已讀（未查證）
    public Task<bool> ViewChannelAsync(string channelId, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Post, "api/v4/channels/members/me/view",
            JsonSerializer.Serialize(new { channel_id = channelId, prev_channel_id = "", collapsed_threads_supported = true }), ct);

    public Task<bool> SetPostUnreadAsync(string postId, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Post, $"api/v4/users/me/posts/{Uri.EscapeDataString(postId)}/set_unread",
            JsonSerializer.Serialize(new { collapsed_threads_supported = true }), ct);

    public Task<bool> SetThreadReadAsync(string teamId, string rootId, long timestamp, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Put, $"api/v4/users/me/teams/{Uri.EscapeDataString(teamId)}/threads/{Uri.EscapeDataString(rootId)}/read/{timestamp.ToString(CultureInfo.InvariantCulture)}", null, ct);

    public Task<bool> SetThreadUnreadAsync(string teamId, string rootId, string postId, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Post,
            $"api/v4/users/me/teams/{Uri.EscapeDataString(teamId)}/threads/{Uri.EscapeDataString(rootId)}/set_unread/{Uri.EscapeDataString(postId)}", null, ct);

    private async Task<bool> ChangeAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        var reply = await SendAsync(method, path, json, authorized: true, ct);
        if (IsMissing(reply)) return false;

        Ensure(reply);
        return true;
    }

    // 訊息被刪掉，或已經不在那個頻道
    private static bool IsMissing(Reply reply) => reply.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden;

    private Task<Reply> SendAsync(HttpMethod method, string path, string? json, bool authorized, CancellationToken ct) =>
        SendRawAsync(http, method, new Uri(Server, path), json, authorized ? Token : null, ct);

    private async Task<string> GetOkAsync(string path, CancellationToken ct)
    {
        var reply = await SendAsync(HttpMethod.Get, path, null, authorized: true, ct);
        Ensure(reply);
        return reply.Body;
    }

    private static void Ensure(Reply reply)
    {
        var code = (int)reply.Status;
        switch (code)
        {
            case >= 200 and < 300:
                return;
            case 401:
                throw new MattermostUnauthorizedException();
            case >= 500:
                throw new PluginUnreachableException(MattermostErrors.ServerDown(code));
            // 登入太頻繁會回 429，筆記沒查到內容格式，照連不到處理
            case 429:
                throw new PluginUnreachableException(Reasons.CannotConnect);
            default:
                throw new PluginUnreachableException($"主機拒絕了要求（HTTP {code}）");
        }
    }

    // 狀態碼分不出原因：帳號或密碼錯、被鎖、被停用都是 401，要看回應的 id
    private static string FindSignInReason(string body)
    {
        const string wrongPassword = "帳號或密碼錯誤";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || Str(doc.RootElement, "id").StartsWith("api.user.login.invalid_credentials", StringComparison.Ordinal))
            {
                return wrongPassword;
            }

            var message = Str(doc.RootElement, "message");
            return message.Length > 0 ? message : wrongPassword;
        }
        catch (JsonException)
        {
            return wrongPassword;
        }
    }

    private static Me ParseMe(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var user = doc.RootElement;
        var notify = user.TryGetProperty("notify_props", out var props) ? props : default;
        var keys = Str(notify, "mention_keys").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mentions = new MentionSettings(keys, Str(notify, "first_name") == "true", Str(notify, "channel") == "true");
        return new Me(Str(user, "id"), Str(user, "username"), Str(user, "first_name"), Str(user, "last_name"), Str(user, "nickname"), mentions);
    }

    private static ChannelMember ParseMember(JsonElement member)
    {
        var notify = member.TryGetProperty("notify_props", out var props) ? props : default;
        return new ChannelMember(Str(member, "channel_id"), Long(member, "last_viewed_at"), Str(notify, "mark_unread") == "mention", Str(notify, "ignore_channel_mentions"));
    }

    internal static Post ParsePost(JsonElement post)
    {
        var props = post.ValueKind == JsonValueKind.Object && post.TryGetProperty("props", out var p) ? p : default;
        return new Post(Str(post, "id"), Str(post, "channel_id"), Str(post, "root_id"), Str(post, "user_id"), Str(post, "message"), Str(post, "type"), Long(post, "create_at"),
            post.TryGetProperty("file_ids", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0,
            IsTrue(props, "from_webhook"), IsTrue(props, "force_notification"), Str(props, "addedUserId"), ParseAttachments(props), ParseFiles(post));
    }

    private static List<PostFile> ParseFiles(JsonElement post)
    {
        var result = new List<PostFile>();
        if (post.ValueKind != JsonValueKind.Object || !post.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object
            || !metadata.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return result;

        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object) continue;
            var hasSize = file.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out _);
            result.Add(new PostFile(Str(file, "name"), hasSize ? size.GetInt64() : null)
            {
                Id = Str(file, "id"), MimeType = Str(file, "mime_type"),
            });
        }
        return result;
    }

    // props 是 map[string]any，值的型別不固定：from_webhook 伺服器寫成字串 "true"，force_notification 由整合程式或外掛設，可能是 JSON true。兩種都收
    private static bool IsTrue(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString() == "true"));

    private static List<PostAttachment> ParseAttachments(JsonElement props)
    {
        var result = new List<PostAttachment>();
        if (props.ValueKind != JsonValueKind.Object || !props.TryGetProperty("attachments", out var list) || list.ValueKind != JsonValueKind.Array) return result;

        foreach (var attachment in list.EnumerateArray())
        {
            if (attachment.ValueKind != JsonValueKind.Object) continue;
            var values = new List<AttachmentField>();
            if (attachment.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            {
                // 值不是字串（數字、物件）的欄位，伺服器不比對，這裡跳過
                values.AddRange(fields.EnumerateArray().Select(f => new AttachmentField(Str(f, "title"), Str(f, "value"))).Where(f => f.Value.Length > 0));
            }
            result.Add(new PostAttachment(Str(attachment, "fallback"), Str(attachment, "pretext"), Str(attachment, "text"), values) { Title = Str(attachment, "title") });
        }
        return result;
    }

    // 欄位不存在、是 null 或型別不對都當成空，主機各版本會少給欄位
    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : "";

    private static long Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n)
            ? n
            : 0;

    internal sealed record Reply(HttpStatusCode Status, string? ContentType, string Body, HttpResponseHeaders Headers);
}
