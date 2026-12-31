using System.Text.Json;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Api;

/// <summary>
/// 自架版和雲端版一樣的部分。兩邊都用第 2 版 API：雲端版也還有，而且留言是文字，第 3 版才是另一種 JSON 格式。
/// </summary>
internal abstract class JiraApi(RestClient rest, Uri server, string version, JiraSignIn signIn) : IJiraApi
{
    private const string IssueFields = "summary,project,creator,reporter,assignee,watches,created,description,comment,attachment";

    public Uri Server { get; } = server;

    public string Version => version;

    public DateTimeOffset ServerNow => rest.ServerNow;

    /// <summary>查詢送到哪裡。給使用者開的網頁一律用 <see cref="Server"/>。</summary>
    protected Uri Entry { get; set; } = server;

    public void Dispose() => rest.Dispose();

    public virtual async Task<JiraUser> GetMeAsync(CancellationToken ct)
    {
        var reply = await GetAsync("myself", ct);
        JiraErrors.ThrowIfFailed(reply, signIn.Kind, isSigningIn: true);
        using var doc = reply.Parse();
        return ReadUser(doc.RootElement);
    }

    public abstract Task<IReadOnlyList<IssueStamp>?> FindUpdatedAsync(string jql, int max, CancellationToken ct);

    public async Task<Issue?> GetIssueAsync(string id, CancellationToken ct)
    {
        var path = $"issue/{Uri.EscapeDataString(id)}?fields={IssueFields}&expand=changelog,renderedFields";
        var reply = await GetAsync(path, ct);

        // 有的單裝了壞掉的外掛，每次都 500。有的只是剛好出錯，再問一次就好
        if (reply.Code == 500) reply = await GetAsync(path, ct);
        if (JiraErrors.IsHidden(reply)) return null;
        using var doc = Read(reply);
        return ReadIssue(doc.RootElement);
    }

    public abstract Task<bool> SaveAttachmentAsync(Attachment attachment, Stream destination, CancellationToken ct);

    public abstract Task<IReadOnlyList<JiraProject>> GetProjectsAsync(CancellationToken ct);

    public abstract string MentionOf(JiraUser user);

    public abstract string SearchWord(JiraUser user);

    public abstract Uri AddressOf(string key, string? commentId);

    protected abstract JiraUser ReadUser(JsonElement json);

    protected Task<RestReply> GetAsync(string path, CancellationToken ct) => rest.SendAsync(HttpMethod.Get, new Uri(Entry, "rest/api/2/" + path), signIn.Apply, ct);

    protected Task<bool> DownloadAsync(Uri address, Stream destination, CancellationToken ct) => rest.DownloadAsync(address, signIn.Apply, destination, ct);

    protected Task<RestReply> GetWithoutSignInAsync(Uri address, CancellationToken ct) => rest.SendAsync(HttpMethod.Get, address, null, ct);

    protected JsonDocument Read(RestReply reply)
    {
        JiraErrors.ThrowIfFailed(reply, signIn.Kind);
        return reply.Parse();
    }

    protected static IEnumerable<IssueStamp> ReadStamps(JsonElement page) =>
        page.List("issues").Select(i => new IssueStamp(i.Text("id"), i.Text("key"), i.Child("fields").Time("updated") ?? default));

    protected static JiraProject ReadProject(JsonElement json) => new(json.Text("key"), json.Text("name"));

    private Issue ReadIssue(JsonElement json)
    {
        var (fields, rendered) = (json.Child("fields"), json.Child("renderedFields"));
        var html = rendered.Child("comment").List("comments").DistinctBy(c => c.Text("id")).ToDictionary(c => c.Text("id"), c => c.Text("body"));

        // 自架版和雲端版的排列順序不一樣，一律自己排
        return new Issue(
            json.Text("id"), json.Text("key"), fields.Text("summary"), fields.Child("project").Text("key"),
            UserOrNull(fields.Child("creator")), UserOrNull(fields.Child("reporter")), UserOrNull(fields.Child("assignee")),
            fields.Child("watches").Flag("isWatching"), fields.Time("created") ?? default, fields.Text("description"), rendered.Text("description"),
            [
                .. fields.Child("comment").List("comments")
                    .Select(c => new Comment(c.Text("id"), UserOrNull(c.Child("author")), c.Time("created") ?? default, c.Text("body"), html.GetValueOrDefault(c.Text("id"), "")))
                    .OrderBy(c => c.At),
            ],
            [
                .. json.Child("changelog").List("histories")
                    .Select(h => new Change(h.Text("id"), UserOrNull(h.Child("author")), h.Time("created") ?? default, [.. h.List("items").Select(ReadField)]))
                    .OrderBy(h => h.At),
            ])
        {
            Attachments = [.. fields.List("attachment").Select(a => new Attachment(a.Text("id"), a.Text("filename"), a.Text("mimeType"), a.Text("content"))
            {
                Size = a.Number("size") is > 0 and var size ? size : null, CreatedAt = a.Time("created") ?? DateTimeOffset.MinValue,
            })],
        };
    }

    private JiraUser? UserOrNull(JsonElement json) => json.ValueKind == JsonValueKind.Object ? ReadUser(json) : null;

    private static FieldChange ReadField(JsonElement item) => new(item.Text("field"), item.Text("from"), item.Text("fromString"), item.Text("to"), item.Text("toString"));
}

/// <summary>自架版，6.3 到 11 都是同一組網址。</summary>
internal sealed class ServerJiraApi(RestClient rest, Uri server, string version, JiraSignIn signIn) : JiraApi(rest, server, version, signIn)
{
    private const int PageSize = 100;

    public override async Task<IReadOnlyList<IssueStamp>?> FindUpdatedAsync(string jql, int max, CancellationToken ct)
    {
        var found = new List<IssueStamp>();
        while (true)
        {
            var reply = await GetAsync($"search?fields=updated&startAt={found.Count}&maxResults={Math.Min(PageSize, max - found.Count)}&jql={Uri.EscapeDataString(jql)}", ct);
            if (reply.Code == 400) return null;
            using var doc = Read(reply);
            var page = ReadStamps(doc.RootElement).ToList();
            found.AddRange(page);

            // Jira 可以設定一頁最多幾筆，給的可能比要的少，所以看總數
            if (page.Count == 0 || found.Count >= max || found.Count >= doc.RootElement.Number("total")) return found;
        }
    }

    public override async Task<IReadOnlyList<JiraProject>> GetProjectsAsync(CancellationToken ct)
    {
        using var doc = Read(await GetAsync("project", ct));
        return [.. doc.RootElement.Items().Select(ReadProject).Take(Limits.ListedProjects)];
    }

    // 主機一律用使用者填的，只有路徑照 Jira 給的。管理員設定的網址可能是內部的名稱，也可能是別人改過的
    public override Task<bool> SaveAttachmentAsync(Attachment attachment, Stream destination, CancellationToken ct)
    {
        if (!Uri.TryCreate(attachment.Address, UriKind.Absolute, out var given) || given.Scheme is not ("https" or "http")
            || !given.AbsolutePath.Contains($"/secure/attachment/{attachment.Id}/", StringComparison.Ordinal)) return Task.FromResult(false);

        // 兩條斜線開頭的路徑當成相對網址的話，會連到別的主機，帳號密碼跟著送過去。所以拿掉多的斜線，直接接在主機後面
        var path = given.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped).TrimStart('/');
        return DownloadAsync(new Uri($"{Server.GetLeftPart(UriPartial.Authority)}/{path}"), destination, ct);
    }

    public override string MentionOf(JiraUser user) => $"[~{user.Name}]";

    public override string SearchWord(JiraUser user) => user.Name;

    public override Uri AddressOf(string key, string? commentId)
    {
        // 沒有 page 的話，上次看的是「歷程」分頁時不會跳到留言
        var comment = commentId is null ? "" : $"?focusedCommentId={commentId}&page=com.atlassian.jira.plugin.system.issuetabpanels:comment-tabpanel#comment-{commentId}";
        return new Uri(Server, $"browse/{Uri.EscapeDataString(key)}{comment}");
    }

    protected override JiraUser ReadUser(JsonElement json)
    {
        var name = json.Text("name");
        return new JiraUser(json.Text("key") is { Length: > 0 } key ? key : name, name, json.Text("displayName") is { Length: > 0 } shown ? shown : name);
    }
}

/// <summary>雲端版。舊的搜尋已經移除（回 410），要用 <c>search/jql</c>。</summary>
internal sealed class CloudJiraApi(RestClient rest, Uri server, string version, JiraSignIn signIn) : JiraApi(rest, server, version, signIn)
{
    private const int PageSize = 100;

    /// <summary>有選 scopes 的 API token 只能走 api.atlassian.com，沒選的走網站自己的網址。官方沒寫怎麼從 token 分辨，所以網站不收時再換。</summary>
    public override async Task<JiraUser> GetMeAsync(CancellationToken ct)
    {
        try
        {
            return await base.GetMeAsync(ct);
        }
        catch (PluginSignInException) when (Entry == Server)
        {
            var reply = await GetWithoutSignInAsync(new Uri(Server, "/_edge/tenant_info"), ct);
            using var doc = reply.IsOk ? reply.TryParse() : null;
            if (doc?.RootElement.Text("cloudId") is not { Length: > 0 } cloudId) throw;

            Entry = new Uri($"https://api.atlassian.com/ex/jira/{Uri.EscapeDataString(cloudId)}/");
            return await base.GetMeAsync(ct);
        }
    }

    public override async Task<IReadOnlyList<IssueStamp>?> FindUpdatedAsync(string jql, int max, CancellationToken ct)
    {
        var found = new List<IssueStamp>();
        for (var next = ""; ;)
        {
            var reply = await GetAsync(
                $"search/jql?fields=updated&maxResults={Math.Min(PageSize, max - found.Count)}&jql={Uri.EscapeDataString(jql)}{(next.Length > 0 ? $"&nextPageToken={Uri.EscapeDataString(next)}" : "")}", ct);
            if (reply.Code == 400) return null;
            using var doc = Read(reply);
            found.AddRange(ReadStamps(doc.RootElement));
            next = doc.RootElement.Text("nextPageToken");
            if (next.Length == 0 || found.Count >= max) return found;
        }
    }

    public override async Task<IReadOnlyList<JiraProject>> GetProjectsAsync(CancellationToken ct)
    {
        var found = new List<JiraProject>();
        while (true)
        {
            using var doc = Read(await GetAsync($"project/search?maxResults=50&startAt={found.Count}", ct));
            var page = doc.RootElement.List("values").Select(ReadProject).ToList();
            found.AddRange(page);
            if (page.Count == 0 || doc.RootElement.Flag("isLast") || found.Count >= Limits.ListedProjects) return found;
        }
    }

    // 不加 redirect 的話會轉到 Atlassian 放檔案的主機
    public override Task<bool> SaveAttachmentAsync(Attachment attachment, Stream destination, CancellationToken ct) =>
        DownloadAsync(new Uri(Entry, $"rest/api/2/attachment/content/{Uri.EscapeDataString(attachment.Id)}?redirect=false"), destination, ct);

    public override string MentionOf(JiraUser user) => $"[~accountid:{user.Id}]";

    public override string SearchWord(JiraUser user) => user.Id;

    public override Uri AddressOf(string key, string? commentId) => new(Server, $"browse/{Uri.EscapeDataString(key)}{(commentId is null ? "" : $"?focusedCommentId={commentId}")}");

    protected override JiraUser ReadUser(JsonElement json)
    {
        var id = json.Text("accountId");
        return new JiraUser(id, "", json.Text("displayName") is { Length: > 0 } shown ? shown : "有人");
    }
}
