using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitHub.Tests;

/// <summary>PR 或 issue 上發生的一件事。</summary>
/// <param name="Type">GraphQL 的型別名稱，例如 <c>IssueComment</c>。</param>
internal sealed record FakeEvent(string Id, string Type, string Actor, DateTimeOffset At, string Body = "", string State = "", string Target = "", bool IsTeam = false);

internal sealed class FakeSubject
{
    public required string Repo { get; init; }
    public required long Number { get; init; }
    public required bool IsPullRequest { get; init; }
    public required string Title { get; init; }
    public required string Author { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public string Body { get; init; } = "";
    public List<FakeEvent> Events { get; } = [];
    public string Id => $"S_{Number}";

    /// <summary>私人 repo，token 沒有勾 repo 時查不到內容。</summary>
    public bool IsHidden { get; set; }
}

internal sealed class FakeThread
{
    public required string Id { get; init; }
    public required string Repo { get; init; }
    public required string Type { get; init; }
    public required string Title { get; set; }
    public required string Reason { get; set; }
    public string? SubjectPath { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastReadAt { get; set; }
    public bool IsUnread { get; set; } = true;
}

/// <summary>假的 GitHub：通知收件匣是 REST，issue 和 PR 發生的事用 GraphQL 查。回應的欄位照官方文件寫，內容是編的。</summary>
internal sealed partial class FakeGitHub(FakeTimeProvider time) : FakeHost
{
    public const string Token = "ghp_secret123456";

    private long _lastId = 5000;

    public string Login { get; set; } = "ming";

    public long UserId { get; set; } = 1;

    public TimeSpan ClockAhead { get; set; }

    public int PollInterval { get; set; } = 60;

    public List<FakeSubject> Subjects { get; } = [];
    public List<FakeThread> Threads { get; } = [];
    public List<string> WatchedRepos { get; } = [];

    /// <summary>自己開的、被加成協作者的、組織裡看得到的。最近有人推 commit 的在前面。</summary>
    public List<string> MyRepos { get; } = [];

    public Dictionary<long, object> Releases { get; } = [];

    /// <summary>轉成網頁的留言，key 是留言、issue 或 PR 的 GraphQL 編號。裡面的圖片網址是簽章過的。</summary>
    public Dictionary<string, string> Html { get; } = [];

    /// <summary>放圖片的主機，key 是整個網址。不用登入。</summary>
    public Dictionary<string, byte[]> Files { get; } = [];

    public DateTimeOffset Now => time.GetUtcNow() + ClockAhead;

    /// <summary>早就開好的，收件匣裡還沒有它。</summary>
    public FakeSubject AddPullRequest(long number, string title = "加上結帳頁", string author = "octocat", string repo = "shop/web", string body = "") => Add(repo, number, true, title, author, Now.AddDays(-2), body);

    public FakeSubject AddIssue(long number, string title = "按鈕按不下去", string author = "octocat", string repo = "shop/web", string body = "") => Add(repo, number, false, title, author, Now.AddDays(-2), body);

    /// <summary>現在剛開的，收件匣出現一筆。</summary>
    public FakeSubject Open(long number, bool isPullRequest, string author = "octocat", string title = "新的東西", string body = "", string reason = "subscribed", string repo = "shop/web")
    {
        var subject = Add(repo, number, isPullRequest, title, author, Now, body);
        Notify(subject, reason);
        return subject;
    }

    /// <summary>發生一件事，收件匣那一筆變成未讀。</summary>
    public FakeEvent Happen(FakeSubject subject, string type, string actor, string reason, string body = "", string state = "", string target = "", bool isTeam = false)
    {
        var happened = new FakeEvent($"N_{++_lastId}", type, actor, Now, body, state, target, isTeam);
        subject.Events.Add(happened);
        Notify(subject, reason);
        return happened;
    }

    public FakeEvent Comment(FakeSubject subject, string actor, string body, string reason = "author") => Happen(subject, "IssueComment", actor, reason, body);

    public FakeThread Notify(FakeSubject subject, string reason)
    {
        var kind = subject.IsPullRequest ? "pulls" : "issues";
        var thread = Threads.Find(t => t.SubjectPath == $"/{kind}/{subject.Number}" && t.Repo == subject.Repo);
        if (thread is null) Threads.Add(thread = new FakeThread { Id = $"{++_lastId}", Repo = subject.Repo, Type = subject.IsPullRequest ? "PullRequest" : "Issue", Title = subject.Title, Reason = reason, SubjectPath = $"/{kind}/{subject.Number}" });
        (thread.Reason, thread.UpdatedAt, thread.IsUnread) = (reason, Now, true);
        return thread;
    }

    /// <summary>不是 issue 也不是 PR 的通知。</summary>
    public FakeThread NotifyOther(string type, string title, string reason, string? path = null, string repo = "shop/web")
    {
        var thread = new FakeThread { Id = $"{++_lastId}", Repo = repo, Type = type, Title = title, Reason = reason, SubjectPath = path, UpdatedAt = Now };
        Threads.Add(thread);
        return thread;
    }

    public void ReadOnTheWeb(FakeThread thread) => (thread.IsUnread, thread.LastReadAt) = (false, Now);

    protected override HttpResponseMessage Respond(Received request)
    {
        if (request.Address.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal))
        {
            return Files.TryGetValue(request.Address.AbsoluteUri, out var file)
                ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(file) { Headers = { ContentType = new("image/png") } } }
                : Reply(HttpStatusCode.NotFound);
        }

        var prefix = request.Address.Host.StartsWith("api.", StringComparison.Ordinal) ? "/" : "/api/v3/";
        if (request.Header("Authorization") != $"Bearer {Token}") return Json(HttpStatusCode.Unauthorized, new { message = "Bad credentials" });
        if (request.Path is "/graphql" or "/api/graphql") return GraphQl(request);
        if (!request.Path.StartsWith(prefix, StringComparison.Ordinal)) return Json(HttpStatusCode.NotFound, new { message = "Not Found" });

        return (request.Method, request.Path[prefix.Length..]) switch
        {
            ("GET", "user") => Ok(new { login = Login, id = UserId }),
            ("GET", "notifications") => Inbox(request),
            ("GET", "user/subscriptions") => Page(request, WatchedRepos.Select(r => (object)Repo(r))),
            ("GET", "user/repos") when request.Query("sort") == "pushed" => Page(request, MyRepos.Select(r => (object)Repo(r))),
            ("GET", var path) when OneThread().Match(path) is { Success: true } m && Threads.Find(t => t.Id == m.Groups[1].Value) is { } thread => Ok(ThreadJson(thread)),
            ("PATCH", var path) when OneThread().Match(path) is { Success: true } m && Threads.Find(t => t.Id == m.Groups[1].Value) is { } thread => MarkRead(thread),
            ("GET", var path) when OneRelease().Match(path) is { Success: true } m && Releases.TryGetValue(long.Parse(m.Groups[1].Value), out var release) => Ok(release),
            _ => Json(HttpStatusCode.NotFound, new { message = "Not Found" }),
        };
    }

    private HttpResponseMessage Inbox(Received request)
    {
        var since = request.Query("since") is { } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : DateTimeOffset.MinValue;
        return Page(request, Threads.Where(t => (t.IsUnread || request.Query("all") == "true") && t.UpdatedAt >= since).OrderByDescending(t => t.UpdatedAt).Select(ThreadJson), ("X-Poll-Interval", $"{PollInterval}"));
    }

    private static object ThreadJson(FakeThread t) => new
    {
        id = t.Id, unread = t.IsUnread, reason = t.Reason, updated_at = Time(t.UpdatedAt), last_read_at = t.LastReadAt is { } read ? Time(read) : null,
        subject = new { title = t.Title, type = t.Type, url = t.SubjectPath is null ? null : $"https://api.github.com/repos/{t.Repo}{t.SubjectPath}", latest_comment_url = (string?)null },
        repository = Repo(t.Repo),
    };

    private HttpResponseMessage MarkRead(FakeThread thread)
    {
        ReadOnTheWeb(thread);
        return Reply(HttpStatusCode.ResetContent);
    }

    // 只看變數就知道要查哪幾張，不解析查詢本身。查詢對不對由另外的檢查比對 GitHub 公開的規格
    private HttpResponseMessage GraphQl(Received request)
    {
        using var doc = JsonDocument.Parse(request.Body);
        var variables = doc.RootElement.GetProperty("variables");
        if (variables.TryGetProperty("id", out var node)) return Ok(new { data = new { node = Html.TryGetValue(node.GetString()!, out var html) ? new { bodyHTML = html } : null } });

        var (data, errors) = (new Dictionary<string, object?>(), new List<object>());
        for (var i = 0; variables.TryGetProperty($"o{i}", out var owner); i++)
        {
            var (repo, number) = ($"{owner.GetString()}/{variables.GetProperty($"r{i}").GetString()}", variables.GetProperty($"n{i}").GetInt64());
            var subject = Subjects.Find(s => s.Repo == repo && s.Number == number);
            if (subject is null or { IsHidden: true })
            {
                data[$"t{i}"] = null;
                errors.Add(new { type = "NOT_FOUND", path = new[] { $"t{i}" }, message = $"Could not resolve to a Repository with the name '{repo}'." });
                continue;
            }

            data[$"t{i}"] = new
            {
                issueOrPullRequest = new
                {
                    __typename = subject.IsPullRequest ? "PullRequest" : "Issue", id = subject.Id, title = subject.Title, body = subject.Body, createdAt = Time(subject.CreatedAt), author = Who(subject.Author),
                    timelineItems = new { nodes = subject.Events.TakeLast(20).Select(e => EventJson(subject, e)) },
                },
            };
        }

        return Ok(errors.Count > 0 ? new { data, errors } : new { data });
    }

    private static object EventJson(FakeSubject subject, FakeEvent e)
    {
        var url = $"https://github.com/{subject.Repo}/{(subject.IsPullRequest ? "pull" : "issues")}/{subject.Number}#{e.Type.ToLowerInvariant()}-{e.Id[2..]}";
        return e.Type switch
        {
            "IssueComment" => new { __typename = e.Type, id = e.Id, url, createdAt = Time(e.At), body = e.Body, author = Who(e.Actor) },
            "PullRequestReview" => new { __typename = e.Type, id = e.Id, url, submittedAt = Time(e.At), state = e.State, body = e.Body, author = Who(e.Actor), comments = new { nodes = e.Target.Length > 0 ? new[] { new { id = $"{e.Id}-1", body = e.Target } } : [] } },
            "ReviewRequestedEvent" => new { __typename = e.Type, id = e.Id, createdAt = Time(e.At), actor = Who(e.Actor), requestedReviewer = e.IsTeam ? (object)new { __typename = "Team", name = e.Target } : new { __typename = "User", login = e.Target } },
            "AssignedEvent" => new { __typename = e.Type, id = e.Id, createdAt = Time(e.At), actor = Who(e.Actor), assignee = new { __typename = "User", login = e.Target } },
            "PullRequestCommit" => new { __typename = e.Type, id = e.Id, commit = new { messageHeadline = e.Body, committedDate = Time(e.At), author = new { name = "Octo Cat", user = Who(e.Actor) } } },
            _ => new { __typename = e.Type, id = e.Id, createdAt = Time(e.At), actor = Who(e.Actor) },
        };
    }

    private FakeSubject Add(string repo, long number, bool isPullRequest, string title, string author, DateTimeOffset at, string body)
    {
        var subject = new FakeSubject { Repo = repo, Number = number, IsPullRequest = isPullRequest, Title = title, Author = author, CreatedAt = at, Body = body };
        Subjects.Add(subject);
        return subject;
    }

    private static object? Who(string login) => login.Length > 0 ? new { login } : null;

    private static object Repo(string fullName) => new { id = 1, name = fullName.Split('/')[1], full_name = fullName, @private = false, html_url = $"https://github.com/{fullName}", owner = new { login = fullName.Split('/')[0] } };

    private HttpResponseMessage Ok(object body) => Json(HttpStatusCode.OK, body);

    private HttpResponseMessage Json(HttpStatusCode status, object body, params (string, string)[] headers) => Reply(status, JsonSerializer.Serialize(body), headers: [("Date", Now.ToString("R")), .. headers]);

    private HttpResponseMessage Page(Received request, IEnumerable<object> all, params (string, string)[] headers)
    {
        var (page, size) = (int.Parse(request.Query("page") ?? "1"), int.Parse(request.Query("per_page") ?? "30"));
        var list = all.ToList();
        var next = list.Count > page * size ? new[] { ("Link", $"<https://api.github.com/notifications?page={page + 1}>; rel=\"next\"") } : [];
        return Json(HttpStatusCode.OK, list.Skip((page - 1) * size).Take(size), [.. headers, .. next]);
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^notifications/threads/(\d+)$")]
    private static partial Regex OneThread();

    [GeneratedRegex(@"^repos/[^/]+/[^/]+/releases/(\d+)$")]
    private static partial Regex OneRelease();
}
