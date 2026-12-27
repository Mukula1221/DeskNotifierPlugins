using System.Net;
using DeskNotifier.Plugins.GitHub.Api;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitHub.Tests;

public class GitHubApiTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeGitHub _host;

    public GitHubApiTests() => _host = new FakeGitHub(_time);

    private GitHubApi Create(string address = "https://github.com", string token = FakeGitHub.Token) => new(new Uri(address), token, _host, _time);

    [Theory]
    [InlineData("https://github.com", "https://api.github.com/user", "https://api.github.com/graphql", "https://github.com/")]
    [InlineData("https://www.github.com/shop/web", "https://api.github.com/user", "https://api.github.com/graphql", "https://github.com/")]
    [InlineData("https://example.ghe.com/shop", "https://api.example.ghe.com/user", "https://api.example.ghe.com/graphql", "https://example.ghe.com/")]
    [InlineData("https://github.example.com:8443/shop", "https://github.example.com:8443/api/v3/user", "https://github.example.com:8443/api/graphql", "https://github.example.com:8443/")]
    public async Task EachKindOfGitHub_HasItsOwnApiAddress(string address, string rest, string graphQl, string web)
    {
        var pr = _host.AddPullRequest(12);
        _host.Notify(pr, "author");
        using var api = Create(address);
        await api.GetMeAsync(CancellationToken.None);
        await api.GetSubjectsAsync((await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None)).Threads, CancellationToken.None);

        Assert.Equal(new Uri(web), api.Server);
        Assert.Equal([rest, graphQl], new[] { _host.Requests[0].Address.AbsoluteUri, _host.Requests[^1].Address.AbsoluteUri });
    }

    [Fact]
    public async Task FineGrainedToken_IsNotSent()
    {
        using var api = Create(token: "github_pat_11ABC_secret");

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => api.GetMeAsync(CancellationToken.None));

        Assert.Equal("GitHub 的通知只能用 classic token，這把是 fine-grained token", error.Message);
        Assert.Empty(_host.Requests);
    }

    [Theory]
    [InlineData(401, "", "", true, "Token 不對或已經過期，請重新輸入")]
    [InlineData(403, "X-OAuth-Scopes", "gist, read:user", true, "這把 token 的權限不夠，要勾 notifications")]
    [InlineData(403, "X-OAuth-Scopes", "", true, "這把 token 的權限不夠，要勾 notifications")]
    [InlineData(403, "X-RateLimit-Remaining", "0", false, "查詢次數太多，晚一點會自動再試")]
    [InlineData(403, "Retry-After", "60", false, "查詢次數太多，晚一點會自動再試")]
    [InlineData(429, "", "", false, "查詢次數太多，晚一點會自動再試")]
    [InlineData(403, "X-GitHub-SSO", "required; url=https://github.com/orgs/shop/sso?token=body-secret", false, "這把 token 還沒授權給組織，到 GitHub 的 token 頁面按「Configure SSO」")]
    [InlineData(403, "", "", false, "GitHub 不讓這把 token 查詢（HTTP 403）")]
    [InlineData(503, "", "", false, "主機暫時無法使用（HTTP 503）")]
    public async Task Problems_AreExplained_WithoutTheBody(int status, string header, string value, bool isSignIn, string expected)
    {
        using var api = Create();
        _host.Intercept = _ => FakeHost.Reply((HttpStatusCode)status, "body-secret", headers: header.Length > 0 ? [(header, value)] : []);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => api.GetUnreadAsync(Start, CancellationToken.None));

        Assert.Equal((isSignIn ? typeof(PluginSignInException) : typeof(PluginUnreachableException), expected), (error.GetType(), error.Message));
        Assert.DoesNotContain("body-secret", error.ToString());
        Assert.DoesNotContain(FakeGitHub.Token, error.ToString());
    }

    [Fact]
    public async Task Inbox_IsRead()
    {
        _host.PollInterval = 120;
        var pr = _host.Notify(_host.AddPullRequest(12), "review_requested");
        _host.ReadOnTheWeb(pr);
        _time.Advance(TimeSpan.FromMinutes(1));
        _host.Notify(_host.Subjects[0], "review_requested");
        _host.NotifyOther("CheckSuite", "CI workflow run failed for main branch", "ci_activity");
        _host.NotifyOther("Commit", "修正結帳", "comment", "/commits/abc123");
        using var api = Create();

        var inbox = await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None);

        Assert.Equal((TimeSpan.FromMinutes(2), true, 3), (inbox.PollInterval, inbox.IsComplete, inbox.Threads.Count));
        var thread = inbox.Threads.Single(t => t.Type == "PullRequest");
        Assert.Equal(("shop", "web", 12L, "review_requested", "加上結帳頁", Start.AddMinutes(1), Start), (thread.Owner, thread.Repo, thread.Number, thread.Reason, thread.Title, thread.UpdatedAt, thread.LastReadAt));
        Assert.Equal(0, inbox.Threads.Single(t => t.Type == "CheckSuite").Number);
        Assert.Equal("abc123", inbox.Threads.Single(t => t.Type == "Commit").Sha);
    }

    [Theory, InlineData(120, 120, true), InlineData(300, 250, false)]
    public async Task Inbox_IsPaged_UpToALimit(int count, int read, bool isComplete)
    {
        for (var i = 1; i <= count; i++) _host.Notify(_host.AddIssue(i), "subscribed");
        using var api = Create();

        var inbox = await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None);

        Assert.Equal((read, isComplete), (inbox.Threads.Count, inbox.IsComplete));
    }

    [Fact]
    public async Task Inbox_WithMissingFields_IsStillRead()
    {
        using var api = Create();
        _host.Intercept = _ => FakeHost.Reply(HttpStatusCode.OK, """[{"id":"9","subject":{"type":"SomethingNew"},"extra":[1]},"奇怪的東西"]""");

        var thread = Assert.Single((await api.GetUnreadAsync(Start, CancellationToken.None)).Threads);

        Assert.Equal(("9", "SomethingNew", "", 0L), (thread.Id, thread.Type, thread.Reason, thread.Number));
    }

    [Fact]
    public async Task Subjects_TellWhatHappened()
    {
        var pr = _host.AddPullRequest(12, body: "說明");
        _host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "ming");
        _host.Happen(pr, "ReviewRequestedEvent", "octocat", "review_requested", target: "前端組", isTeam: true);
        _host.Happen(pr, "AssignedEvent", "octocat", "assign", target: "ming");
        _host.Happen(pr, "PullRequestReview", "hubot", "author", body: "可以", state: "APPROVED");
        _host.Happen(pr, "PullRequestReview", "hubot", "author", state: "CHANGES_REQUESTED");
        _host.Happen(pr, "PullRequestReview", "hubot", "author", state: "COMMENTED", target: "這一行要改");
        _host.Happen(pr, "PullRequestCommit", "octocat", "author", body: "修正結帳");
        _host.Comment(pr, "octocat", "看一下");
        _host.Happen(pr, "ClosedEvent", "octocat", "author");
        _host.Happen(pr, "ReopenedEvent", "octocat", "author");
        _host.Happen(pr, "MergedEvent", "octocat", "author");
        _host.Happen(pr, "SomethingNewEvent", "octocat", "author");
        using var api = Create();
        var threads = (await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None)).Threads;

        var subject = (await api.GetSubjectsAsync(threads, CancellationToken.None))[threads[0].Id];

        Assert.Equal(("加上結帳頁", "說明", "octocat", Start.AddDays(-2)), (subject.Title, subject.Body, subject.Author, subject.CreatedAt));
        Assert.Equal(
            [
                (EventKind.AskReview, "octocat", "", "ming", false), (EventKind.AskReview, "octocat", "", "前端組", true), (EventKind.Assign, "octocat", "", "ming", false),
                (EventKind.Approve, "hubot", "可以", "", false), (EventKind.RequestChanges, "hubot", "", "", false), (EventKind.Review, "hubot", "這一行要改", "", false),
                (EventKind.Commit, "octocat", "修正結帳", "", false), (EventKind.Comment, "octocat", "看一下", "", false), (EventKind.Close, "octocat", "", "", false),
                (EventKind.Reopen, "octocat", "", "", false), (EventKind.Merge, "octocat", "", "", false),
            ],
            subject.Events.Select(e => (e.Kind, e.Actor, e.Body, e.Target, e.IsTeam)));
        Assert.All(subject.Events, e => Assert.Equal(Start, e.At));
    }

    // 一次查好幾個，其中一個沒有權限時，其他的照樣讀得到
    [Fact]
    public async Task Subjects_TheOnesWithoutPermission_AreLeftOut()
    {
        _host.Notify(_host.AddPullRequest(12), "author");
        _host.Notify(_host.AddIssue(34, repo: "shop/secret"), "author");
        _host.Subjects[1].IsHidden = true;
        using var api = Create();
        var threads = (await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None)).Threads;

        var subjects = await api.GetSubjectsAsync(threads, CancellationToken.None);

        Assert.Equal([threads.Single(t => t.Repo == "web").Id], subjects.Keys);
    }

    [Fact]
    public async Task Subjects_AreAskedInBatches()
    {
        for (var i = 1; i <= 45; i++) _host.Notify(_host.AddIssue(i), "author");
        using var api = Create();
        var threads = (await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None)).Threads;

        Assert.Equal(45, (await api.GetSubjectsAsync(threads, CancellationToken.None)).Count);
        Assert.Equal(3, _host.Requests.Count(r => r.Path == "/graphql"));
    }

    // 舊的 GitHub Enterprise 可能看不懂查詢。只少了細節，通知照樣要送
    [Theory, InlineData(200, """{"errors":[{"message":"Field 'x' doesn't exist"}]}"""), InlineData(403, "{}"), InlineData(500, "")]
    public async Task Subjects_WhenGraphQlDoesNotWork_AreEmpty(int status, string body)
    {
        _host.Notify(_host.AddPullRequest(12), "author");
        using var api = Create();
        var threads = (await api.GetUnreadAsync(Start.AddDays(-1), CancellationToken.None)).Threads;
        _host.Intercept = _ => FakeHost.Reply((HttpStatusCode)status, body);

        Assert.Empty(await api.GetSubjectsAsync(threads, CancellationToken.None));
    }

    [Fact]
    public async Task Release_IsRead_OrNull()
    {
        _host.Releases[77] = new { tag_name = "v1.2.0", name = "二月版", body = "- 新功能", author = new { login = "octocat" } };
        using var api = Create();

        Assert.Equal(new Release("v1.2.0", "二月版", "- 新功能"), await api.GetReleaseAsync("shop", "web", 77, CancellationToken.None));
        Assert.Null(await api.GetReleaseAsync("shop", "web", 78, CancellationToken.None));
    }

    [Fact]
    public async Task MarkRead_ChangesTheInbox()
    {
        var thread = _host.Notify(_host.AddPullRequest(12), "author");
        using var api = Create();

        Assert.False(await api.MarkReadAsync(thread.Id, thread.UpdatedAt.AddSeconds(-1), CancellationToken.None));
        Assert.True(thread.IsUnread);
        Assert.True(await api.MarkReadAsync(thread.Id, thread.UpdatedAt, CancellationToken.None));
        Assert.False(thread.IsUnread);
        Assert.True(await api.MarkReadAsync("404", thread.UpdatedAt, CancellationToken.None));

        _host.Intercept = r => r.Method == "PATCH" ? FakeHost.Reply(HttpStatusCode.NotModified) : null;
        Assert.True(await api.MarkReadAsync(thread.Id, thread.UpdatedAt, CancellationToken.None));
    }

    // 有權限的、Watch 別人的、只收過通知的都要選得到
    [Fact]
    public async Task Repos_AreAllThatMayNotifyYou_EachListedOnce()
    {
        _host.WatchedRepos.AddRange(Enumerable.Range(1, 120).Select(i => $"shop/r{i}"));
        _host.MyRepos.AddRange(["ming/notes", "Shop/R1"]);
        _host.ReadOnTheWeb(_host.Notify(_host.AddPullRequest(12, repo: "other/thing"), "mention"));
        using var api = Create();

        var repos = await api.GetReposAsync(CancellationToken.None);

        Assert.Equal(122, repos.Count);
        Assert.Subset(repos.ToHashSet(), new HashSet<string>(["shop/r1", "shop/r120", "ming/notes", "other/thing"]));
    }

    // GitHub 不會自動 Watch 新的 repo，自己開的也一樣
    [Fact]
    public async Task Repos_WhenNothingIsWatched_AreYourOwn()
    {
        _host.MyRepos.AddRange(["ming/notes", "lab/try"]);
        using var api = Create();

        Assert.Equal(["lab/try", "ming/notes"], (await api.GetReposAsync(CancellationToken.None)).Order());
    }

    // 設定畫面最多等 30 秒，一頁大約要 1 秒
    [Fact]
    public async Task Repos_TooManyToList_StopsInTime_AndKeepsTheRecentOnes()
    {
        _host.MyRepos.AddRange(Enumerable.Range(1, 1200).Select(i => $"big/r{i}"));
        using var api = Create();

        var repos = await api.GetReposAsync(CancellationToken.None);

        Assert.Equal((1000, true, false), (repos.Count, repos.Contains("big/r1"), repos.Contains("big/r1200")));
        Assert.InRange(_host.Requests.Count, 1, 15);
    }
}
