using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitLab.Tests;

internal sealed record FakePerson(long Id, string Username, string Name);

internal sealed class FakeProject
{
    public required long Id { get; init; }
    public required string Path { get; init; }
    public string Names { get; init; } = "";
    public bool IsPersonal { get; init; }
    public string Level { get; set; } = "global";
    public Dictionary<string, bool?> LevelEvents { get; } = [];
    public DateTimeOffset LastActivityAt { get; set; }
}

internal sealed class FakeItem
{
    public required FakeProject Project { get; init; }
    public required string Kind { get; init; }
    public required long Iid { get; init; }
    public required string Title { get; init; }
    public required FakePerson Author { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public string Description { get; init; } = "";
    public string Branch { get; init; } = "";
    public bool IsSubscribed { get; set; }

    /// <summary>沒有權限或被刪掉，單獨查會回 404。</summary>
    public bool IsHidden { get; set; }

    public bool IsMergeRequest => Kind == "MergeRequest";
}

internal sealed record FakeTodo(long Id, string Action, FakePerson Author, FakeItem? Item, long NoteId, string Body, DateTimeOffset At, string TargetType, string Address);

internal sealed record FakeEvent(long Id, string Action, string TargetType, FakeProject Project, FakeItem? Item, FakePerson Author, DateTimeOffset At, long NoteId, string Body, string NoteableType, string Branch);

internal sealed record FakePipeline(long Id, FakeProject Project, string Status, string Branch, string Source, FakePerson User, DateTimeOffset UpdatedAt);

/// <summary>假的 GitLab。回應的欄位照官方文件和公開主機的格式寫，內容是編的。</summary>
internal sealed partial class FakeGitLab(FakeTimeProvider time) : FakeHost
{
    public const string Token = "glpat-secret-123456";
    public static readonly Uri Address = new("https://gitlab.example.com");
    public static readonly FakePerson Me = new(1, "ming", "王小明");
    public static readonly FakePerson Hua = new(2, "hua", "李小華");

    private long _lastId = 1000;

    public string Version { get; set; } = "19.7.1-ee";

    /// <summary>13.0 的格式：動態沒有編號，專案的動態不寫 WorkItem。</summary>
    public bool IsOld { get; set; }

    public FakePerson SignedInAs { get; set; } = Me;

    /// <summary>主機的時鐘比這台電腦快多少。</summary>
    public TimeSpan ClockAhead { get; set; }

    public string GlobalLevel { get; set; } = "participating";

    public Dictionary<string, bool?> GlobalEvents { get; } = [];

    /// <summary>群組路徑對到等級，沒寫的是 global。</summary>
    public Dictionary<string, string> GroupLevels { get; } = [];

    public List<FakeProject> Projects { get; } = [];
    public List<FakeItem> Items { get; } = [];
    public List<FakeTodo> Todos { get; } = [];
    public List<FakeEvent> Events { get; } = [];
    public List<FakePipeline> Pipelines { get; } = [];

    /// <summary>上傳的檔案，key 是「專案編號/secret/檔名」。17.4 才有這個 API。</summary>
    public Dictionary<string, byte[]> Uploads { get; } = [];

    public DateTimeOffset Now => time.GetUtcNow() + ClockAhead;

    public FakeProject AddProject(long id, string path, string level = "global", string names = "", bool isPersonal = false)
    {
        var project = new FakeProject { Id = id, Path = path, Level = level, Names = names, IsPersonal = isPersonal, LastActivityAt = Now };
        Projects.Add(project);
        return project;
    }

    /// <summary>早就開好的 MR，不會產生動態。</summary>
    public FakeItem AddMergeRequest(FakeProject project, long iid, string title = "加上結帳頁", FakePerson? author = null, bool isSubscribed = true, string description = "", string branch = "checkout") =>
        Add(new FakeItem { Project = project, Kind = "MergeRequest", Iid = iid, Title = title, Author = author ?? Hua, CreatedAt = Now.AddDays(-2), IsSubscribed = isSubscribed, Description = description, Branch = branch });

    public FakeItem AddIssue(FakeProject project, long iid, string title = "按鈕按不下去", FakePerson? author = null, bool isSubscribed = true, string description = "") =>
        Add(new FakeItem { Project = project, Kind = "Issue", Iid = iid, Title = title, Author = author ?? Hua, CreatedAt = Now.AddDays(-2), IsSubscribed = isSubscribed, Description = description });

    /// <summary>現在剛開的。</summary>
    public FakeItem Open(FakeProject project, string kind, long iid, FakePerson by, string title = "新的東西", string description = "", bool isSubscribed = false)
    {
        var item = Add(new FakeItem { Project = project, Kind = kind, Iid = iid, Title = title, Author = by, CreatedAt = Now, IsSubscribed = isSubscribed, Description = description, Branch = "new-things" });
        AddEvent("opened", item, by);
        return item;
    }

    public FakeTodo AddTodo(string action, FakeItem item, FakePerson? by = null, long noteId = 0, string body = "")
    {
        var todo = new FakeTodo(++_lastId, action, by ?? Hua, item, noteId, body, Now, item.Kind, AddressOf(item, noteId));
        Todos.Add(todo);
        return todo;
    }

    /// <summary>不屬於專案的待辦，例如 SSH key 快到期。</summary>
    public FakeTodo AddLooseTodo(string action, string targetType, string body, string address)
    {
        var todo = new FakeTodo(++_lastId, action, SignedInAs, null, 0, body, Now, targetType, address);
        Todos.Add(todo);
        return todo;
    }

    public FakeEvent Comment(FakeItem item, FakePerson by, string text, string targetType = "Note")
    {
        var id = ++_lastId;
        return Record(new FakeEvent(id, "commented on", targetType, item.Project, item, by, Now, id + 500_000, text, item.Kind, ""));
    }

    /// <summary>commit、snippet 這類沒有編號的東西上的留言。</summary>
    public FakeEvent CommentElsewhere(FakeProject project, FakePerson by, string text, string noteableType)
    {
        var id = ++_lastId;
        return Record(new FakeEvent(id, "commented on", "Note", project, null, by, Now, id + 500_000, text, noteableType, ""));
    }

    public FakeEvent AddEvent(string action, FakeItem item, FakePerson by) =>
        Record(new FakeEvent(++_lastId, action, item.Kind, item.Project, item, by, Now, 0, "", "", ""));

    public FakeEvent Push(FakeProject project, string branch, FakePerson by, string action = "pushed to") =>
        Record(new FakeEvent(++_lastId, action, "", project, null, by, Now, 0, "", "", branch));

    public FakePipeline RunPipeline(FakeProject project, string status, string branch = "main", FakePerson? by = null, string source = "push", long? id = null)
    {
        var pipeline = new FakePipeline(id ?? ++_lastId, project, status, branch, source, by ?? Me, Now);
        Pipelines.RemoveAll(p => p.Id == pipeline.Id);
        Pipelines.Add(pipeline);
        return pipeline;
    }

    public static string AddressOf(FakeItem item, long noteId = 0) =>
        $"{Address}{item.Project.Path}/-/{(item.IsMergeRequest ? "merge_requests" : "issues")}/{item.Iid}{(noteId > 0 ? $"#note_{noteId}" : "")}";

    protected override HttpResponseMessage Respond(Received request)
    {
        var path = request.Path;
        if (!path.StartsWith("/api/v4/", StringComparison.Ordinal))
            return Reply(HttpStatusCode.Found, "<html>", "text/html", ("Location", $"{Address}users/sign_in"));
        if (request.Header("PRIVATE-TOKEN") != Token) return Json(HttpStatusCode.Unauthorized, new { message = "401 Unauthorized" });

        return (request.Method, path["/api/v4/".Length..]) switch
        {
            ("GET", "version") => Ok(new { version = Version, revision = "abc1234" }),
            ("GET", "user") => Ok(Person(SignedInAs)),
            ("GET", "todos") => Page(request, Todos.OrderByDescending(t => t.Id).Select(TodoJson)),
            ("GET", "events") => Ok(Events.OrderByDescending(e => e.Id).Take(20).Select(EventJson)),
            ("GET", "notification_settings") => Ok(LevelJson(GlobalLevel, GlobalEvents)),
            ("GET", "projects") => Page(request, Projects
                .Where(p => request.Query("last_activity_after") is not { } after || p.LastActivityAt > DateTimeOffset.Parse(after, CultureInfo.InvariantCulture))
                .OrderByDescending(p => p.LastActivityAt).Select(ProjectJson)),
            ("POST", var rest) when MarkAsDone().Match(rest) is { Success: true } m => Todos.RemoveAll(t => t.Id == Id(m)) > 0 ? Ok(new { id = Id(m), state = "done" }) : NotFound(),
            ("GET", var rest) when GroupSettings().Match(rest) is { Success: true } m =>
                Ok(LevelJson(GroupLevels.GetValueOrDefault(Uri.UnescapeDataString(m.Groups[1].Value), "global"), [])),
            ("GET", var rest) when InProject().Match(rest) is { Success: true } m && Projects.Find(p => p.Id == Id(m)) is { } project => InProject(request, project, m.Groups[2].Value),
            _ => NotFound(),
        };
    }

    private HttpResponseMessage InProject(Received request, FakeProject project, string rest)
    {
        if (rest == "") return Ok(ProjectJson(project));
        if (rest == "/notification_settings") return Ok(LevelJson(project.Level, project.LevelEvents));
        if (rest.StartsWith("/uploads/", StringComparison.Ordinal))
        {
            return !IsOld && Uploads.TryGetValue($"{project.Id}/{Uri.UnescapeDataString(rest["/uploads/".Length..])}", out var file)
                ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(file) { Headers = { ContentType = new("image/png") } } }
                : NotFound();
        }

        if (rest == "/events")
        {
            var after = DateTime.Parse(request.Query("after")!, CultureInfo.InvariantCulture).AddDays(1);
            return Page(request, Events.Where(e => e.Project == project && e.At.UtcDateTime >= after).OrderByDescending(e => e.Id).Select(EventJson));
        }

        if (rest == "/pipelines")
        {
            var found = Pipelines.Where(p => p.Project == project);
            if (request.Query("username") is { } username) found = found.Where(p => p.User.Username == username);
            if (request.Query("updated_after") is { } since) found = found.Where(p => p.UpdatedAt > DateTimeOffset.Parse(since, CultureInfo.InvariantCulture));
            if (request.Query("ref") is { } branch) found = found.Where(p => p.Branch == branch);
            return Page(request, found.OrderByDescending(p => p.Id).Select(p => new { id = p.Id, project_id = p.Project.Id, status = p.Status, source = p.Source, @ref = p.Branch, sha = "a1b2c3", created_at = Time(p.UpdatedAt), updated_at = Time(p.UpdatedAt) }));
        }

        if (rest == "/merge_requests")
            return Page(request, Items.Where(i => i.Project == project && i.IsMergeRequest && i.Branch == request.Query("source_branch")).Select(i => ItemJson(i, withSubscribed: false)));

        var one = OneItem().Match(rest);
        var item = one.Success ? Items.Find(i => i.Project == project && i.IsMergeRequest == (one.Groups[1].Value == "merge_requests") && i.Iid == long.Parse(one.Groups[2].Value)) : null;
        return item is null or { IsHidden: true } ? NotFound() : Ok(ItemJson(item, withSubscribed: true));
    }

    private FakeItem Add(FakeItem item)
    {
        Items.Add(item);
        return item;
    }

    private FakeEvent Record(FakeEvent happened)
    {
        Events.Add(happened);
        happened.Project.LastActivityAt = Now;
        return happened;
    }

    private HttpResponseMessage Ok(object body) => Json(HttpStatusCode.OK, body);

    private HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, new { message = "404 Not found" });

    private HttpResponseMessage Json(HttpStatusCode status, object body, params (string, string)[] headers) =>
        Reply(status, System.Text.Json.JsonSerializer.Serialize(body), headers: [("Date", Now.ToString("R")), .. headers]);

    private HttpResponseMessage Page(Received request, IEnumerable<object> all)
    {
        var (page, size) = (int.Parse(request.Query("page") ?? "1"), int.Parse(request.Query("per_page") ?? "20"));
        var list = all.ToList();
        var next = list.Count > page * size ? $"{page + 1}" : "";
        return Json(HttpStatusCode.OK, list.Skip((page - 1) * size).Take(size), ("X-Next-Page", next));
    }

    private static object Person(FakePerson p) => new { id = p.Id, username = p.Username, name = p.Name, state = "active", avatar_url = "https://example.com/a.png", web_url = $"{Address}{p.Username}" };

    private static object ProjectJson(FakeProject p) => new
    {
        id = p.Id, name = p.Path.Split('/')[^1], path = p.Path.Split('/')[^1], path_with_namespace = p.Path,
        name_with_namespace = p.Names.Length > 0 ? p.Names : p.Path.Replace("/", " / "), web_url = $"{Address}{p.Path}", last_activity_at = Time(p.LastActivityAt),
        @namespace = new { id = p.Id + 9000, kind = p.IsPersonal ? "user" : "group", full_path = p.Path[..p.Path.LastIndexOf('/')] },
    };

    private static object ItemJson(FakeItem i, bool withSubscribed)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = i.Iid + 70_000, ["iid"] = i.Iid, ["project_id"] = i.Project.Id, ["title"] = i.Title, ["description"] = i.Description.Length > 0 ? i.Description : null,
            ["state"] = "opened", ["created_at"] = Time(i.CreatedAt), ["author"] = Person(i.Author), ["web_url"] = AddressOf(i),
        };
        if (i.IsMergeRequest) body["source_branch"] = i.Branch;
        if (withSubscribed) body["subscribed"] = i.IsSubscribed;
        return body;
    }

    private static object TodoJson(FakeTodo t)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = t.Id, ["author"] = Person(t.Author), ["action_name"] = t.Action, ["target_type"] = t.TargetType, ["target_url"] = t.Address,
            ["body"] = t.Body.Length > 0 ? t.Body : t.Item?.Title, ["state"] = "pending", ["created_at"] = Time(t.At), ["updated_at"] = Time(t.At),
            ["target"] = t.Item is null ? new { id = 5 } : ItemJson(t.Item, withSubscribed: false),
        };
        if (t.Item is { Project: var p }) body["project"] = new { id = p.Id, name = p.Path.Split('/')[^1], path_with_namespace = p.Path };
        return body;
    }

    private object EventJson(FakeEvent e)
    {
        var body = new Dictionary<string, object?>
        {
            ["project_id"] = e.Project.Id, ["action_name"] = e.Action, ["target_id"] = e.NoteId > 0 ? e.NoteId : e.Item?.Iid + 70_000, ["target_iid"] = e.NoteId > 0 ? e.NoteId : e.Item?.Iid,
            ["target_type"] = e.TargetType switch { "" => null, "Issue" when !IsOld && e.Action == "closed" => "WorkItem", var type => type },
            ["target_title"] = e.Item?.Title, ["created_at"] = Time(e.At), ["author_id"] = e.Author.Id, ["author"] = Person(e.Author), ["author_username"] = e.Author.Username,
        };
        if (!IsOld) body["id"] = e.Id;
        if (e.NoteId > 0)
        {
            body["note"] = new
            {
                id = e.NoteId, type = e.TargetType == "Note" ? null : e.TargetType, body = e.Body, author = Person(e.Author), created_at = Time(e.At), system = false,
                noteable_id = 88, noteable_type = e.NoteableType, noteable_iid = e.Item?.Iid,
            };
        }

        if (e.Branch.Length > 0) body["push_data"] = new { commit_count = 1, action = "pushed", ref_type = "branch", @ref = e.Branch, commit_title = "修正結帳" };
        return body;
    }

    // 只有 custom 才有 events，沒設過的項目是 null
    private static object LevelJson(string level, Dictionary<string, bool?> events) =>
        level == "custom" ? new { level, events = (object)events } : new { level };

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static long Id(Match match) => long.Parse(match.Groups[1].Value);

    [GeneratedRegex("^todos/(\\d+)/mark_as_done$")]
    private static partial Regex MarkAsDone();

    [GeneratedRegex("^groups/([^/]+)/notification_settings$")]
    private static partial Regex GroupSettings();

    [GeneratedRegex("^projects/(\\d+)(/.*)?$")]
    private static partial Regex InProject();

    [GeneratedRegex("^/(issues|merge_requests)/(\\d+)$")]
    private static partial Regex OneItem();
}
