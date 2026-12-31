using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Api;

internal sealed partial class GitHubApi : IGitHubApi
{
    private const int InboxPageSize = 50;
    private const int RepoPageSize = 100;

    private readonly RestClient _rest;
    private readonly string _token;
    private readonly Uri _api;
    private readonly Uri _graphQl;

    /// <param name="address">使用者填的網址，後面可以帶 repo，只看主機。</param>
    /// <param name="handler">Dispose 時一起關掉。</param>
    public GitHubApi(Uri address, string token, HttpMessageHandler handler, TimeProvider time)
    {
        (_rest, _token) = (new RestClient(handler, time), token);
        (Server, _api, _graphQl) = address.Host switch
        {
            "github.com" or "www.github.com" or "api.github.com" => (new Uri("https://github.com/"), new Uri("https://api.github.com/"), new Uri("https://api.github.com/graphql")),

            // GitHub 代管、資料放在指定地區的
            var host when host.EndsWith(".ghe.com", StringComparison.Ordinal) => (new Uri($"https://{host}/"), new Uri($"https://api.{host}/"), new Uri($"https://api.{host}/graphql")),

            // 自己架的 GitHub Enterprise Server
            _ => (new Uri($"https://{address.Authority}/"), new Uri($"https://{address.Authority}/api/v3/"), new Uri($"https://{address.Authority}/api/graphql")),
        };
    }

    public Uri Server { get; }

    public DateTimeOffset ServerNow => _rest.ServerNow;

    public void Dispose() => _rest.Dispose();

    public async Task<Me> GetMeAsync(CancellationToken ct)
    {
        // 送出去也只會被拒絕，不如直接說清楚
        if (_token.StartsWith("github_pat_", StringComparison.Ordinal)) throw new PluginSignInException("GitHub 的通知只能用 classic token，這把是 fine-grained token");

        using var doc = Read(await GetAsync("user", ct));
        return new Me(doc.RootElement.Text("login"), doc.RootElement.Number("id"));
    }

    public async Task<Inbox> GetUnreadAsync(DateTimeOffset since, CancellationToken ct)
    {
        var (threads, interval) = (new List<GitHubThread>(), TimeSpan.Zero);
        for (var page = 1; page <= Limits.ThreadPages; page++)
        {
            var reply = await GetAsync($"notifications?per_page={InboxPageSize}&page={page}&since={Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))}", ct);
            using var doc = Read(reply);
            threads.AddRange(doc.RootElement.Items().Where(t => t.ValueKind == JsonValueKind.Object).Select(ReadThread));
            if (int.TryParse(reply.Header("X-Poll-Interval"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) interval = TimeSpan.FromSeconds(seconds);
            if (!HasNextPage(reply)) return new Inbox(threads, true, interval);
        }

        return new Inbox(threads, false, interval);
    }

    public async Task<IReadOnlyDictionary<string, Subject>> GetSubjectsAsync(IReadOnlyList<GitHubThread> threads, CancellationToken ct)
    {
        var found = new Dictionary<string, Subject>();
        foreach (var batch in threads.Chunk(Limits.ThreadsPerQuery))
        {
            var reply = await _rest.SendAsync(HttpMethod.Post, _graphQl, SignIn, ct, SubjectQuery.Build(batch));

            // 只是少了細節，通知照樣要送，所以查不到就算了
            using var doc = reply.IsOk ? reply.TryParse() : null;
            if (doc is null) continue;
            foreach (var (id, subject) in SubjectQuery.Read(doc.RootElement, batch)) found[id] = subject;
        }

        return found;
    }

    public async Task<string> GetHtmlAsync(string id, CancellationToken ct)
    {
        const string query = "query($id: ID!) { node(id: $id) { ... on Comment { bodyHTML } } }";
        var reply = await _rest.SendAsync(HttpMethod.Post, _graphQl, SignIn, ct, JsonSerializer.Serialize(new { query, variables = new { id } }));
        using var doc = reply.IsOk ? reply.TryParse() : null;
        return doc?.RootElement.Child("data").Child("node").Text("bodyHTML") ?? "";
    }

    public Task<bool> SaveFileAsync(Uri address, Stream destination, CancellationToken ct) => _rest.DownloadAsync(address, prepare: null, destination, ct);

    public async Task<Release?> GetReleaseAsync(string owner, string repo, long id, CancellationToken ct)
    {
        var reply = await GetAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/releases/{id}", ct);
        using var doc = reply.IsOk ? reply.TryParse() : null;
        return doc is null ? null : new Release(doc.RootElement.Text("tag_name"), doc.RootElement.Text("name"), doc.RootElement.Text("body"));
    }

    public async Task<bool> MarkReadAsync(string threadId, DateTimeOffset upTo, CancellationToken ct)
    {
        var path = $"notifications/threads/{Uri.EscapeDataString(threadId)}";
        var current = await GetAsync(path, ct);
        if (current.Code == 404) return true;
        using var doc = Read(current);
        if (doc.RootElement.Time("updated_at") > upTo) return false;

        // 304 是本來就讀過了
        var reply = await _rest.SendAsync(HttpMethod.Patch, new Uri(_api, path), SignIn, ct);
        if (reply.Code is not (304 or 404)) GitHubErrors.ThrowIfFailed(reply);
        return true;
    }

    public async Task<IReadOnlyList<string>> GetReposAsync(CancellationToken ct)
    {
        var repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var inbox = Read(await GetAsync($"notifications?all=true&per_page={InboxPageSize}", ct)))
            repos.UnionWith(inbox.RootElement.Items().Select(t => t.Child("repository").Text("full_name")).Where(n => n.Length > 0));

        // GitHub 不會自動 Watch 新的 repo，自己開的也一樣，所以有權限的也要列
        foreach (var list in new[] { "user/subscriptions?", "user/repos?sort=pushed&" })
        {
            for (var page = 1; repos.Count < Limits.ListedRepos; page++)
            {
                var reply = await GetAsync($"{list}per_page={RepoPageSize}&page={page}", ct);
                using var doc = Read(reply);
                repos.UnionWith(doc.RootElement.Items().Select(r => r.Text("full_name")).Where(n => n.Length > 0));
                if (!HasNextPage(reply)) break;
            }
        }

        return [.. repos];
    }

    private void SignIn(HttpRequestMessage request) => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

    private Task<RestReply> GetAsync(string path, CancellationToken ct) => _rest.SendAsync(HttpMethod.Get, new Uri(_api, path), SignIn, ct);

    private static JsonDocument Read(RestReply reply)
    {
        GitHubErrors.ThrowIfFailed(reply);
        return reply.Parse();
    }

    private static bool HasNextPage(RestReply reply) => reply.Header("Link")?.Contains("rel=\"next\"", StringComparison.Ordinal) == true;

    private static GitHubThread ReadThread(JsonElement json)
    {
        var (subject, name) = (json.Child("subject"), json.Child("repository").Text("full_name").Split('/', 2));

        // 只取網址最後面的編號，其他的自己組，不照著它給的網址連過去
        var address = subject.Text("url");
        var number = NumberAtTheEnd().Match(address) is { Success: true } found ? long.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var sha = CommitAtTheEnd().Match(address) is { Success: true } commit ? commit.Groups[1].Value : "";
        return new GitHubThread(
            json.Text("id"), json.Text("reason"), subject.Text("type"), subject.Text("title"), json.Time("updated_at") ?? default, json.Time("last_read_at"),
            name[0], name.ElementAtOrDefault(1) ?? "", number, sha);
    }

    [GeneratedRegex(@"/(?:issues|pulls|discussions|releases)/(\d{1,18})$")]
    private static partial Regex NumberAtTheEnd();

    [GeneratedRegex("/commits/([0-9a-f]{6,64})$")]
    private static partial Regex CommitAtTheEnd();
}
