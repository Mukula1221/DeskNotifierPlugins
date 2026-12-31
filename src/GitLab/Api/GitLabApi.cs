using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeskNotifier.Plugins.GitLab.Api;

internal sealed partial class GitLabApi : IGitLabApi
{
    private const int PageSize = 100;

    private readonly RestClient _rest;
    private readonly string _token;

    private GitLabApi(RestClient rest, Uri server, string token) => (_rest, Server, _token) = (rest, server, token);

    public Uri Server { get; }

    public DateTimeOffset ServerNow => _rest.ServerNow;

    /// <param name="address">使用者填的網址，後面可以帶群組或專案。</param>
    /// <param name="handler">Dispose 時一起關掉。</param>
    public static async Task<IGitLabApi> ConnectAsync(Uri address, string token, HttpMessageHandler handler, TimeProvider time, CancellationToken ct)
    {
        var rest = new RestClient(handler, time);
        try
        {
            return new GitLabApi(rest, await rest.FindServerAsync(address, "api/v4/version", IsGitLab, ct), token);
        }
        catch
        {
            rest.Dispose();
            throw;
        }
    }

    public void Dispose() => _rest.Dispose();

    public async Task<string> GetVersionAsync(CancellationToken ct)
    {
        var reply = await GetAsync("version", ct);
        if (GitLabErrors.IsHidden(reply)) return "";
        using var doc = Read(reply);
        return doc.RootElement.Text("version");
    }

    public async Task<Person> GetMeAsync(CancellationToken ct)
    {
        using var doc = Read(await GetAsync("user", ct));
        return ReadPerson(doc.RootElement);
    }

    public async Task<TodoList> GetPendingTodosAsync(CancellationToken ct)
    {
        var (todos, isComplete) = await GetPagesAsync("todos?state=pending", Limits.TodoPages, ReadTodo, _ => true, ct);
        return new TodoList(todos!, isComplete);
    }

    public async Task<IReadOnlyList<Activity>> GetLatestActivitiesAsync(CancellationToken ct)
    {
        using var doc = Read(await GetAsync("events?scope=all", ct));
        return [.. doc.RootElement.Items().Select(ReadActivity)];
    }

    public async Task<IReadOnlyList<Activity>?> GetProjectActivitiesAsync(long projectId, DateTimeOffset since, CancellationToken ct)
    {
        // after 只收日期，而且不含那一天，所以往前一天，多的在這裡丟掉
        var after = since.UtcDateTime.Date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (activities, _) = await GetPagesAsync($"projects/{projectId}/events?after={after}", Limits.CatchUpPages, ReadActivity, a => a.At >= since, ct, canBeHidden: true);
        return activities?.Where(a => a.At >= since).ToList();
    }

    public async Task<IReadOnlyList<Project>> GetProjectsAsync(DateTimeOffset? activeSince, int max, CancellationToken ct)
    {
        var active = activeSince is { } since ? $"&last_activity_after={Uri.EscapeDataString(Iso(since))}" : "";
        var pages = (max + PageSize - 1) / PageSize;
        var (projects, _) = await GetPagesAsync($"projects?membership=true&simple=true&order_by=last_activity_at&sort=desc{active}", pages, ReadProject, _ => true, ct);
        return [.. projects!.Take(max)];
    }

    public Task<Project?> GetProjectAsync(long projectId, CancellationToken ct) => GetOneAsync($"projects/{projectId}", ReadProject, ct);

    public Task<NotificationLevel?> GetProjectLevelAsync(long projectId, CancellationToken ct) =>
        GetOneAsync($"projects/{projectId}/notification_settings", ReadLevel, ct);

    public Task<NotificationLevel?> GetGroupLevelAsync(string path, CancellationToken ct) =>
        GetOneAsync($"groups/{Uri.EscapeDataString(path)}/notification_settings", ReadLevel, ct);

    public async Task<NotificationLevel> GetGlobalLevelAsync(CancellationToken ct)
    {
        using var doc = Read(await GetAsync("notification_settings", ct));
        return ReadLevel(doc.RootElement);
    }

    public Task<Item?> GetItemAsync(ItemRef item, CancellationToken ct) => GetOneAsync(
        $"projects/{item.ProjectId}/{(item.Kind == ItemKind.MergeRequest ? "merge_requests" : "issues")}/{item.Iid}",
        json => new Item(item, json.Text("title"), json.Text("description"), json.Child("author").Number("id"), json.Time("created_at") ?? default, json.Flag("subscribed")), ct);

    public async Task<Item?> FindMergeRequestAsync(long projectId, string branch, CancellationToken ct)
    {
        // 清單裡沒有 subscribed，找到之後要再查一次那一個
        var iid = await GetOneAsync($"projects/{projectId}/merge_requests?state=opened&per_page=1&source_branch={Uri.EscapeDataString(branch)}",
            json => json.Items().Select(m => new ItemRef(projectId, ItemKind.MergeRequest, m.Number("iid"))).FirstOrDefault(), ct, isSearch: true);
        return iid is null ? null : await GetItemAsync(iid, ct);
    }

    public async Task<IReadOnlyList<Pipeline>?> GetPipelinesAsync(long projectId, string username, DateTimeOffset since, CancellationToken ct) =>
        await GetOneAsync(
            $"projects/{projectId}/pipelines?per_page=50&username={Uri.EscapeDataString(username)}&updated_after={Uri.EscapeDataString(Iso(since))}",
            json => json.Items().Select(p => ReadPipeline(p, projectId)).ToList(), ct, isSearch: true);

    public async Task<string?> GetPreviousStatusAsync(Pipeline pipeline, CancellationToken ct) =>
        await GetOneAsync(
            $"projects/{pipeline.ProjectId}/pipelines?per_page=20&ref={Uri.EscapeDataString(pipeline.Branch)}",
            json => json.Items().Where(p => p.Number("id") < pipeline.Id).Select(p => p.Text("status")).FirstOrDefault(s => s is "success" or "failed"), ct, isSearch: true);

    public async Task<bool> MarkDoneAsync(long todoId, CancellationToken ct)
    {
        var reply = await _rest.SendAsync(HttpMethod.Post, Address($"todos/{todoId}/mark_as_done"), SignIn, ct);
        if (GitLabErrors.IsHidden(reply)) return false;
        GitLabErrors.ThrowIfFailed(reply, scope: "api");
        return true;
    }

    // 沒帶 token 時 GitLab 回 401 和一段 JSON。路徑不對時是轉到登入畫面，或回一個網頁
    private static bool IsGitLab(RestReply reply)
    {
        if (!reply.IsOk && reply.Code != 401) return false;
        using var doc = reply.TryParse();
        return doc is not null && (doc.RootElement.Text("version").Length > 0 || doc.RootElement.Text("message").Contains("401", StringComparison.Ordinal));
    }

    public Task<bool> SaveUploadAsync(Upload upload, Stream destination, CancellationToken ct) =>
        _rest.DownloadAsync(Address($"projects/{upload.ProjectId}/uploads/{Uri.EscapeDataString(upload.Secret)}/{Uri.EscapeDataString(upload.Name)}"), SignIn, destination, ct);

    private void SignIn(HttpRequestMessage request) => request.Headers.Add("PRIVATE-TOKEN", _token);

    private Uri Address(string path) => new(Server, "api/v4/" + path);

    private Task<RestReply> GetAsync(string path, CancellationToken ct) => _rest.SendAsync(HttpMethod.Get, Address(path), SignIn, ct);

    private static JsonDocument Read(RestReply reply)
    {
        GitLabErrors.ThrowIfFailed(reply);
        return reply.Parse();
    }

    // 500 有兩種：剛好出錯的，再問一次就好。在大專案裡搜尋（isSearch）而逾時的，再問只會再等一次
    private async Task<T?> GetOneAsync<T>(string path, Func<JsonElement, T?> read, CancellationToken ct, bool isSearch = false) where T : class
    {
        var reply = await GetAsync(path, ct);
        if (reply.Code == 500 && !isSearch) reply = await GetAsync(path, ct);
        if (GitLabErrors.IsHidden(reply)) return null;
        using var doc = Read(reply);
        return read(doc.RootElement);
    }

    // isWanted 是 false 的那一筆之後就更舊了，不用再看下一頁
    // canBeHidden：查不到時回傳 null。待辦不能這樣，不然會以為全部都完成了，把通知都標成已讀
    private async Task<(List<T>? Items, bool IsComplete)> GetPagesAsync<T>(string path, int maxPages, Func<JsonElement, T> read, Func<T, bool> isWanted, CancellationToken ct, bool canBeHidden = false)
    {
        var items = new List<T>();
        for (var page = 1; page <= maxPages; page++)
        {
            var reply = await GetAsync($"{path}{(path.Contains('?') ? '&' : '?')}per_page={PageSize}&page={page}", ct);
            if (canBeHidden && GitLabErrors.IsHidden(reply)) return (null, false);

            using var doc = Read(reply);
            var count = 0;
            foreach (var json in doc.RootElement.Items())
            {
                count++;
                if (json.ValueKind == JsonValueKind.Object) items.Add(read(json));
            }

            // 看不到的動態會從這一頁拿掉，所以這一頁沒滿不代表沒有下一頁，要看標頭
            var hasMore = reply.Header("X-Next-Page") is { } next ? next.Length > 0 : count == PageSize;
            if (!hasMore || (items.Count > 0 && !isWanted(items[^1]))) return (items, true);
        }

        return (items, false);
    }

    private static Person ReadPerson(JsonElement json)
    {
        var username = json.Text("username");
        var name = json.Text("name") is { Length: > 0 } written ? written : username;
        return new Person(json.Number("id"), username, name.Length > 0 ? name : "有人");
    }

    private static Todo ReadTodo(JsonElement json)
    {
        var (project, target, address) = (json.Child("project"), json.Child("target"), json.Text("target_url"));
        var noteId = NoteAnchor().Match(address) is { Success: true } note ? long.Parse(note.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        return new Todo(
            json.Number("id"), json.Text("action_name"), ReadPerson(json.Child("author")), json.Time("created_at") ?? default,
            project.Number("id"), project.Text("path_with_namespace"), ReadRef(project.Number("id"), json.Text("target_type"), target.Number("iid")),
            target.Text("title"), target.Text("description"), target.Text("source_branch"), noteId, json.Text("body"), address);
    }

    private static Activity ReadActivity(JsonElement json)
    {
        var (note, push, projectId) = (json.Child("note"), json.Child("push_data"), json.Number("project_id"));
        var (action, targetType, at) = (json.Text("action_name"), json.Text("target_type"), json.Time("created_at") ?? default);
        var isNote = note.ValueKind == JsonValueKind.Object;
        var item = isNote ? ReadRef(projectId, note.Text("noteable_type"), note.Number("noteable_iid")) : ReadRef(projectId, targetType, json.Number("target_iid"));
        var branch = push.Text("ref_type") == "branch" ? push.Text("ref") : "";
        var kind = action switch
        {
            _ when isNote => note.Flag("system") ? ActivityKind.Other : ActivityKind.Commented,
            "approved" when item is not null => ActivityKind.Approved,
            "opened" when item is not null => ActivityKind.Opened,
            "closed" when item is not null => ActivityKind.Closed,
            "accepted" when item is not null => ActivityKind.Merged,
            "pushed to" or "pushed new" when branch.Length > 0 => ActivityKind.Pushed,
            _ => ActivityKind.Other,
        };

        // 13.3 以前沒有編號，用這幾樣湊一個。同一個人同一刻對同一個東西做同一件事，不會有兩次
        var key = json.Number("id") is > 0 and var id
            ? $"e{id}"
            : "x" + Progress.StampOf($"{at:O}|{projectId}|{action}|{targetType}|{json.Number("target_id")}|{branch}|{json.Number("author_id")}");
        return new Activity(
            key, kind, projectId, item, json.Text("target_title"), ReadPerson(json.Child("author")), at,
            note.Number("id"), note.Text("body"), note.Text("noteable_type"), branch);
    }

    // 新版把 issue 改成 WorkItem，網址和編號都一樣
    private static ItemRef? ReadRef(long projectId, string type, long iid) => (type, iid) switch
    {
        (_, <= 0) => null,
        ("MergeRequest", _) => new ItemRef(projectId, ItemKind.MergeRequest, iid),
        ("Issue" or "WorkItem", _) => new ItemRef(projectId, ItemKind.Issue, iid),
        _ => null,
    };

    private static Project ReadProject(JsonElement json)
    {
        var groups = new List<string>();
        if (json.Child("namespace") is var space && space.Text("kind") == "group")
        {
            for (var path = space.Text("full_path"); path.Length > 0; path = path.LastIndexOf('/') is > 0 and var at ? path[..at] : "") groups.Add(path);
        }

        return new Project(json.Number("id"), json.Text("path_with_namespace"), json.Text("name_with_namespace"), groups);
    }

    private static NotificationLevel ReadLevel(JsonElement json)
    {
        var events = new Dictionary<string, bool>();
        if (json.Child("events") is { ValueKind: JsonValueKind.Object } saved)
        {
            // null 是沒動過，照 GitLab 的預設，所以不放進去
            foreach (var one in saved.EnumerateObject())
            {
                if (one.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) events[one.Name] = one.Value.GetBoolean();
            }
        }

        return new NotificationLevel(json.Text("level"), events);
    }

    private static Pipeline ReadPipeline(JsonElement json, long projectId) => new(
        json.Number("id"), projectId, json.Text("status"), json.Text("ref"), json.Text("source"), json.Time("updated_at") ?? json.Time("created_at") ?? default);

    private static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"#note_(\d{1,18})$")]
    private static partial Regex NoteAnchor();
}
