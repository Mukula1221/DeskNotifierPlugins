using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Jira.Tests;

/// <summary>三種格式的 Jira。欄位的差別照 6.3 的官方文件，和公開的 10.3 自架版、雲端版主機實際的回應。</summary>
public enum Flavor
{
    /// <summary>6.3：沒有 deploymentType，使用者沒有 key，沒有 creator，不收 token。</summary>
    Old,
    /// <summary>10.3 自架版：使用者的 key 和帳號名稱不一樣。</summary>
    New,
    Cloud,
}

/// <param name="Key">自架版的使用者編號，雲端版是 accountId。</param>
internal sealed record FakeUser(string Key, string Name, string DisplayName);

internal sealed record FakeComment(string Id, FakeUser By, string Body, string Html, DateTimeOffset At);

/// <param name="Items">欄位、原本的編號、原本的文字、新的編號、新的文字。</param>
internal sealed record FakeChange(string Id, FakeUser? By, DateTimeOffset At, IReadOnlyList<(string Field, string? From, string? FromText, string? To, string? ToText)> Items);

internal sealed record FakeAttachment(string Id, string Name, string MimeType, byte[] Bytes);

internal sealed class FakeIssue
{
    public required string Id { get; init; }
    public required string Key { get; init; }
    public required string Summary { get; set; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required FakeUser Creator { get; init; }
    public FakeUser? Assignee { get; set; }
    public FakeUser? Reporter { get; set; }
    public string Status { get; set; } = "待辦";
    public string Description { get; set; } = "";

    /// <summary>Jira 轉好的 HTML，沒給的話包成一段。</summary>
    public string? DescriptionHtml { get; set; }
    public HashSet<FakeUser> Watchers { get; } = [];
    public List<FakeComment> Comments { get; } = [];
    public List<FakeChange> Changes { get; } = [];
    public List<FakeAttachment> Attachments { get; } = [];
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>單獨查這張單時回的狀態碼，平常是 200。</summary>
    public HttpStatusCode Answers { get; set; } = HttpStatusCode.OK;

    /// <summary>單獨查這張單時，內容大到讀不下來。</summary>
    public bool IsHuge { get; set; }
}

internal sealed partial class FakeJira(FakeTimeProvider time, Flavor flavor) : FakeHost
{
    public const string Password = "pw-secret-456";
    public const string AccessToken = "pat-secret-789";
    public const string CloudId = "11223344-a1b2-3b33-c444-def123456789";
    public static readonly Uri Address = new("https://jira.example.com");

    private long _lastId = 10_000;
    private int _failures;

    public Flavor Flavor => flavor;

    public FakeUser Me { get; set; } = flavor switch
    {
        Flavor.Old => new("ming.lee", "ming.lee", "李小明"),
        Flavor.New => new("JIRAUSER10100", "ming.lee", "李小明"),
        _ => new("5b10a2844c20165700ede21g", "", "李小明"),
    };

    public FakeUser Hua { get; } = flavor switch
    {
        Flavor.Old => new("hua", "hua", "王小華"),
        Flavor.New => new("JIRAUSER10200", "hua", "王小華"),
        _ => new("712020:f3ead299-948c-4174-b1e1-febcf4fb56bb", "", "王小華"),
    };

    public string Email => "ming@example.com";

    public string Version { get; set; } = flavor switch
    {
        Flavor.Old => "6.3.15",
        Flavor.New => "10.3.26",
        _ => "1001.0.0-SNAPSHOT",
    };

    public TimeSpan ClockAhead { get; set; }

    /// <summary>管理員把關注功能關掉，JQL 用到 watcher 就回 400。</summary>
    public bool IsWatchingOff { get; set; }

    /// <summary>沒登入時連版本都不給看。</summary>
    public bool HidesVersion { get; set; }

    /// <summary>停用了帳號密碼，連對不對都不看。11 版的預設就是這樣，照公開的 11.3 主機實際的回應。</summary>
    public bool RefusesPasswords { get; set; }

    /// <summary>雲端版的 API token 選了哪些 scope，這種 token 只能走 api.atlassian.com。沒選 scope 的 token 是 null。</summary>
    public HashSet<string>? Scopes { get; init; }

    public List<FakeIssue> Issues { get; } = [];

    public DateTimeOffset Now => time.GetUtcNow() + ClockAhead;

    /// <summary>早就開好的單。</summary>
    public FakeIssue AddIssue(string key, string summary = "按鈕按不下去", FakeUser? assignee = null, FakeUser? reporter = null, bool iWatch = false) =>
        Add(key, summary, Hua, assignee, reporter, iWatch, Now.AddDays(-2), "");

    /// <summary>現在剛開的單。</summary>
    public FakeIssue Create(string key, FakeUser by, string summary = "新的單", FakeUser? assignee = null, string description = "", bool iWatch = false) =>
        Add(key, summary, by, assignee, by, iWatch, Now, description);

    public string MentionOf(FakeUser user) => flavor == Flavor.Cloud ? $"[~accountid:{user.Key}]" : $"[~{user.Name}]";

    /// <param name="html">Jira 轉好的 HTML，沒給的話包成一段。</param>
    public FakeComment Comment(FakeIssue issue, FakeUser by, string body, string? html = null)
    {
        var comment = new FakeComment($"{++_lastId}", by, body, html ?? $"<p>{WebUtility.HtmlEncode(body)}</p>", Now);
        issue.Comments.Add(comment);
        issue.UpdatedAt = Now;
        return comment;
    }

    public FakeChange Change(FakeIssue issue, FakeUser? by, params (string Field, string? From, string? FromText, string? To, string? ToText)[] items)
    {
        var change = new FakeChange($"{++_lastId}", by, Now, items);
        issue.Changes.Add(change);
        issue.UpdatedAt = Now;
        foreach (var item in items)
        {
            if (item.Field == "status") issue.Status = item.ToText!;
            if (item.Field == "assignee") issue.Assignee = new[] { Me, Hua }.FirstOrDefault(u => u.Key == item.To);
        }

        return change;
    }

    public FakeChange Assign(FakeIssue issue, FakeUser by, FakeUser? to) =>
        Change(issue, by, ("assignee", issue.Assignee?.Key, issue.Assignee?.DisplayName, to?.Key, to?.DisplayName));

    public FakeChange Move(FakeIssue issue, FakeUser by, string to) => Change(issue, by, ("status", "1", issue.Status, "2", to));

    protected override HttpResponseMessage Respond(Received request)
    {
        // 雲端版有兩個入口：網站自己的網址，和 api.atlassian.com 加上 cloudId
        var isGateway = flavor == Flavor.Cloud && request.Address.Host == "api.atlassian.com";
        if (flavor == Flavor.Cloud && !isGateway && request.Path == "/_edge/tenant_info") return Ok(new { cloudId = CloudId });

        if (flavor != Flavor.Cloud && request.Path.StartsWith("/secure/attachment/", StringComparison.Ordinal))
        {
            // 沒登入時轉到登入畫面
            var file = Issues.SelectMany(i => i.Attachments).FirstOrDefault(a => request.Path == $"/secure/attachment/{a.Id}/{Uri.EscapeDataString(a.Name)}");
            return !IsSignedIn(request, false, out _) ? Reply(HttpStatusCode.Found, headers: ("Location", "https://jira.example.com/login.jsp")) : file is null ? Reply(HttpStatusCode.NotFound) : File(file);
        }

        var root = isGateway ? $"/ex/jira/{CloudId}/rest/api/2/" : "/rest/api/2/";
        if (!request.Path.StartsWith(root, StringComparison.Ordinal)) return Reply(HttpStatusCode.NotFound, "<html>找不到</html>", "text/html");

        var path = request.Path[root.Length..];
        if (path == "serverInfo" && !HidesVersion) return Ok(ServerInfo());
        if (!IsSignedIn(request, isGateway, out var refused)) return refused;
        if (Scopes?.Contains(path == "myself" ? "read:jira-user" : "read:jira-work") == false) return Json(HttpStatusCode.Unauthorized, new { code = 401, message = "Unauthorized; scope does not match" });

        return path switch
        {
            "myself" => Ok(User(Me)),
            "search" when flavor == Flavor.Cloud => Fail(HttpStatusCode.Gone, "The requested API has been removed."),
            "search" => Search(request),
            "search/jql" when flavor == Flavor.Cloud => Search(request),
            "project" => Ok(Projects().Select(p => new { id = "1", key = p, name = $"{p} 專案" })),
            "project/search" when flavor == Flavor.Cloud => ProjectPage(request),
            var one when OneIssue().Match(one) is { Success: true } m && Issues.Find(i => i.Id == m.Groups[1].Value) is { } issue => Single(request, issue),
            var one when flavor == Flavor.Cloud && one.StartsWith("attachment/content/", StringComparison.Ordinal) && Issues.SelectMany(i => i.Attachments).FirstOrDefault(a => one.EndsWith($"/{a.Id}", StringComparison.Ordinal)) is { } file =>
                request.Query("redirect") == "false" ? File(file) : Reply(HttpStatusCode.SeeOther, headers: ("Location", "https://api.media.example/file")),
            _ => Fail(HttpStatusCode.NotFound, "Issue Does Not Exist"),
        };
    }

    private static HttpResponseMessage File(FakeAttachment file) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(file.Bytes) { Headers = { ContentType = new(file.MimeType) } } };

    private bool IsSignedIn(Received request, bool isGateway, out HttpResponseMessage refused)
    {
        var basic = (string name, string secret) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{name}:{secret}"));
        var given = request.Header("Authorization");
        if (RefusesPasswords && given?.StartsWith("Basic ", StringComparison.Ordinal) == true)
        {
            refused = Json(HttpStatusCode.Forbidden, new { message = "Basic Authentication has been disabled on this instance." });
            return false;
        }

        var isRight = flavor switch
        {
            Flavor.Cloud => given == basic(Email, AccessToken) && isGateway == (Scopes is not null),
            Flavor.New => given == basic(Me.Name, Password) || given == $"Bearer {AccessToken}",
            _ => given == basic(Me.Name, Password),
        };
        if (isRight && _failures < 3)
        {
            _failures = 0;
            refused = null!;
            return true;
        }

        if (given is not null) _failures++;
        refused = _failures >= 3
            ? Json(HttpStatusCode.Forbidden, new { message = "denied" }, ("X-Seraph-LoginReason", "AUTHENTICATION_DENIED"), ("X-Authentication-Denied-Reason", "CAPTCHA_CHALLENGE; login-url=https://jira.example.com/login.jsp"))
            : Json(HttpStatusCode.Unauthorized, new { message = "Client must be authenticated to access this resource." }, ("X-Seraph-LoginReason", "AUTHENTICATED_FAILED"));
        return false;
    }

    // 只看得懂插件會寫的那幾種條件
    private HttpResponseMessage Search(Received request)
    {
        var jql = request.Query("jql")!;
        if (IsWatchingOff && jql.Contains("watcher")) return Fail(HttpStatusCode.BadRequest, "Field 'watcher' does not exist or you do not have permission to view it.");

        var since = Now.AddMinutes(-int.Parse(Minutes().Match(jql).Groups[1].Value));
        var word = flavor == Flavor.Cloud ? Me.Key : Me.Name;
        bool Finds(string field, string text) => jql.Contains($"{field} ~ \"\\\"{word}\\\"\"") && text.Contains(word);
        var found = Issues.Where(i => i.UpdatedAt >= since && (
                (jql.Contains("assignee = currentUser()") && i.Assignee == Me) || (jql.Contains("reporter = currentUser()") && i.Reporter == Me)
                || (jql.Contains("watcher = currentUser()") && i.Watchers.Contains(Me)) || i.Comments.Any(c => Finds("comment", c.Body)) || Finds("description", i.Description)))
            .OrderByDescending(i => i.UpdatedAt).Select(i => (object)new { id = i.Id, key = i.Key, fields = new { updated = Time(i.UpdatedAt) } }).ToList();

        var size = int.Parse(request.Query("maxResults")!);
        if (flavor != Flavor.Cloud)
        {
            var from = int.Parse(request.Query("startAt") ?? "0");
            return Ok(new { startAt = from, maxResults = size, total = found.Count, issues = found.Skip(from).Take(size) });
        }

        var at = int.Parse(request.Query("nextPageToken")?["page-".Length..] ?? "0");
        return at + size < found.Count
            ? Ok(new { issues = found.Skip(at).Take(size), nextPageToken = $"page-{at + size}", isLast = false })
            : Ok(new { issues = found.Skip(at).Take(size), isLast = true });
    }

    private HttpResponseMessage Single(Received request, FakeIssue issue)
    {
        if (issue.IsHuge) return Reply(HttpStatusCode.OK, new string(' ', CommonLimits.MaxResponseSize + 1));
        if (issue.Answers != HttpStatusCode.OK) return Fail(issue.Answers, "problem");

        var fields = new Dictionary<string, object?>
        {
            ["summary"] = issue.Summary, ["status"] = new { name = issue.Status, id = "1" }, ["project"] = new { key = issue.Key.Split('-')[0], name = "商店" },
            ["assignee"] = issue.Assignee is null ? null : User(issue.Assignee), ["reporter"] = issue.Reporter is null ? null : User(issue.Reporter),
            ["created"] = Time(issue.CreatedAt), ["updated"] = Time(issue.UpdatedAt), ["description"] = issue.Description.Length > 0 ? issue.Description : null,
            ["watches"] = new { watchCount = issue.Watchers.Count, isWatching = issue.Watchers.Contains(Me) },
            ["comment"] = new { startAt = 0, maxResults = issue.Comments.Count, total = issue.Comments.Count, comments = issue.Comments.Select(c => new { id = c.Id, author = User(c.By), body = c.Body, created = Time(c.At), updated = Time(c.At) }) },
        };
        // 網址用管理員設定的主機，和使用者填的可能不一樣
        if (request.Query("fields")!.Split(',').Contains("attachment"))
        {
            fields["attachment"] = issue.Attachments.Select(a => new { id = a.Id, filename = a.Name, mimeType = a.MimeType, size = a.Bytes.Length, created = Time(issue.CreatedAt.AddMinutes(int.Parse(a.Id))), content = flavor == Flavor.Cloud ? $"https://jira.example.com/rest/api/2/attachment/content/{a.Id}" : $"http://jira-old.internal.example/secure/attachment/{a.Id}/{Uri.EscapeDataString(a.Name)}" });
        }

        if (flavor != Flavor.Old) fields["creator"] = User(issue.Creator);

        // 雲端版的異動紀錄是新的在前
        var changes = flavor == Flavor.Cloud ? Enumerable.Reverse(issue.Changes) : issue.Changes;
        return Ok(new
        {
            id = issue.Id, key = issue.Key, fields,
            renderedFields = new
            {
                description = issue.DescriptionHtml ?? (issue.Description.Length > 0 ? $"<p>{WebUtility.HtmlEncode(issue.Description)}</p>" : ""),
                comment = new { comments = issue.Comments.Select(c => new { id = c.Id, body = c.Html, created = "剛剛" }) },
            },
            changelog = new
            {
                startAt = 0, total = issue.Changes.Count,
                histories = changes.Select(c => c.By is null
                    ? (object)new { id = c.Id, created = Time(c.At), items = c.Items.Select(ChangeItem) }
                    : new { id = c.Id, author = User(c.By), created = Time(c.At), items = c.Items.Select(ChangeItem) }),
            },
        });
    }

    private static object ChangeItem((string Field, string? From, string? FromText, string? To, string? ToText) i) => new Dictionary<string, object?>
    {
        ["field"] = i.Field, ["fieldtype"] = i.Field is "Sprint" or "Rank" ? "custom" : "jira", ["from"] = i.From, ["fromString"] = i.FromText, ["to"] = i.To, ["toString"] = i.ToText,
    };

    private FakeIssue Add(string key, string summary, FakeUser by, FakeUser? assignee, FakeUser? reporter, bool iWatch, DateTimeOffset at, string description)
    {
        var issue = new FakeIssue { Id = $"{++_lastId}", Key = key, Summary = summary, Creator = by, Assignee = assignee, Reporter = reporter ?? Hua, CreatedAt = at, UpdatedAt = at, Description = description };
        if (iWatch) issue.Watchers.Add(Me);
        Issues.Add(issue);
        return issue;
    }

    private object ServerInfo() => flavor switch
    {
        Flavor.Old => new { baseUrl = "https://jira.example.com", version = Version, versionNumbers = Numbers(), buildNumber = 6346, serverTitle = "公司的 Jira" },
        _ => new { baseUrl = "https://jira.example.com", version = Version, versionNumbers = Numbers(), deploymentType = flavor == Flavor.Cloud ? "Cloud" : "Server", serverTitle = "公司的 Jira" },
    };

    private int[] Numbers() => [.. Version.Split('-')[0].Split('.').Select(int.Parse)];

    private object User(FakeUser user) => flavor switch
    {
        Flavor.Old => new { name = user.Name, displayName = user.DisplayName, active = true },
        Flavor.New => new { name = user.Name, key = user.Key, displayName = user.DisplayName, active = true },
        _ => new { accountId = user.Key, displayName = user.DisplayName, active = true, accountType = "atlassian" },
    };

    private List<string> Projects() => [.. Issues.Select(i => i.Key.Split('-')[0]).Distinct()];

    private HttpResponseMessage ProjectPage(Received request)
    {
        var (from, size, all) = (int.Parse(request.Query("startAt") ?? "0"), int.Parse(request.Query("maxResults") ?? "50"), Projects());
        return Ok(new { startAt = from, maxResults = size, total = all.Count, isLast = from + size >= all.Count, values = all.Skip(from).Take(size).Select(p => new { id = "1", key = p, name = $"{p} 專案" }) });
    }

    private HttpResponseMessage Ok(object body) => Json(HttpStatusCode.OK, body);

    private HttpResponseMessage Fail(HttpStatusCode status, string message) => Json(status, new { errorMessages = new[] { message }, errors = new { } });

    private HttpResponseMessage Json(HttpStatusCode status, object body, params (string, string)[] headers) =>
        Reply(status, System.Text.Json.JsonSerializer.Serialize(body), headers: [("Date", Now.ToString("R")), ("X-AREQUESTID", "123x456x1"), .. headers]);

    // 10.3 的更新時間只到秒
    private static string Time(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "+0800";

    [GeneratedRegex(@"updated >= -(\d+)m")]
    private static partial Regex Minutes();

    [GeneratedRegex(@"^issue/(\d+)$")]
    private static partial Regex OneIssue();
}
