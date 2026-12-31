using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.PluginSdk;
using ThreadState = DeskNotifier.Plugins.Mattermost.Api.ThreadState;

namespace DeskNotifier.Plugins.Mattermost.Tests.Fakes;

/// <summary>
/// 記憶體裡的 Mattermost：頻道、成員、訊息都放在清單裡，測試直接改。每次呼叫都記在 <see cref="Calls"/>。
/// 只接受自己發出去的 token，<see cref="ExpireTokens"/> 之後舊的 token 都回 401。
/// </summary>
internal sealed class FakeMattermostApi : IMattermostApi
{
    public const string Password = "pw-secret-456";

    private readonly Lock _gate = new();
    private readonly List<string> _calls = [];
    private readonly HashSet<string> _validTokens = [];
    private int _issued;

    public Uri Server { get; } = new("https://chat.example.com/");

    public string? Token { get; set; }

    public Me Me { get; set; } = new("me", "ming", "小明", "王", "", new MentionSettings([], false, true));

    public bool CollapsedThreads { get; set; }

    public List<Team> Teams { get; } = [new("t1", "team-a", "團隊甲")];

    public List<Channel> Channels { get; } = [];

    public List<ChannelMember> Members { get; } = [];

    public List<Post> Posts { get; } = [];

    public Dictionary<string, User> Users { get; } = [];

    /// <summary>自己追蹤的討論串，key 是第一則的識別碼。不在這裡的回 null（主機回 404）。</summary>
    public Dictionary<string, ThreadState> Threads { get; } = [];

    public Dictionary<string, int> MemberCounts { get; } = [];

    /// <summary>密碼登入一律被拒，像密碼被改掉。</summary>
    public bool RejectSignIn { get; set; }

    /// <summary>這些呼叫（寫法同 <see cref="Calls"/>）不管 token 對不對都回 401。</summary>
    public HashSet<string> AlwaysUnauthorized { get; } = [];

    /// <summary>這些呼叫（寫法同 <see cref="Calls"/>）丟指定的例外，像斷網或主機拒絕。</summary>
    public Dictionary<string, Exception> Errors { get; } = [];

    /// <summary>這些呼叫回傳「主機找不到或不讓改」，例如「ViewChannel d1」。</summary>
    public HashSet<string> Refused { get; } = [];

    public Exception? SignOutError { get; set; }

    public bool IsDisposed { get; private set; }

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    public int SignInCount => Calls.Count(c => c == "SignIn");

    /// <summary>主機那邊先發一個 token，像上一次執行留下來的。</summary>
    public string IssueToken()
    {
        lock (_gate)
        {
            var token = $"tok-secret-{++_issued}";
            _validTokens.Add(token);
            return token;
        }
    }

    public void ExpireTokens()
    {
        lock (_gate) _validTokens.Clear();
    }

    public void Dispose() => IsDisposed = true;

    public Task<Me> SignInAsync(string account, string password, CancellationToken ct)
    {
        Record("SignIn");
        if (RejectSignIn || account != "ming" || password != Password) throw new PluginSignInException("帳號或密碼錯誤");

        Token = IssueToken();
        return Task.FromResult(Me);
    }

    public Task<Me> GetMeAsync(CancellationToken ct) => Authorized("GetMe", ct, () => Me);

    public async Task SignOutAsync(CancellationToken ct)
    {
        Record("SignOut");
        ct.ThrowIfCancellationRequested();
        if (SignOutError is not null) throw SignOutError;

        lock (_gate) _validTokens.Remove(Token ?? "");
        Token = null;
        await Task.CompletedTask;
    }

    public Task<IReadOnlyList<Team>> GetTeamsAsync(CancellationToken ct) => Authorized<IReadOnlyList<Team>>("GetTeams", ct, () => [.. Teams]);

    public Task<IReadOnlyList<Channel>> GetMyChannelsAsync(CancellationToken ct) => Authorized<IReadOnlyList<Channel>>("GetChannels", ct, () => [.. Channels]);

    public Task<IReadOnlyList<ChannelMember>> GetMyChannelMembersAsync(CancellationToken ct) =>
        Authorized<IReadOnlyList<ChannelMember>>("GetMembers", ct, () => [.. Members]);

    public Task<IReadOnlyList<Post>> GetPostsSinceAsync(string channelId, long sinceMs, CancellationToken ct) =>
        Authorized<IReadOnlyList<Post>>($"GetPosts {channelId} {sinceMs}", ct,
            () => [.. Posts.Where(p => p.ChannelId == channelId && p.CreateAt > sinceMs).OrderBy(p => p.CreateAt)]);

    public Task<User?> GetUserAsync(string userId, CancellationToken ct) =>
        Authorized($"GetUser {userId}", ct, () => Users.GetValueOrDefault(userId));

    public Task<ThreadState?> GetThreadAsync(string teamId, string rootId, CancellationToken ct) =>
        Authorized($"GetThread {teamId} {rootId}", ct, () => Threads.GetValueOrDefault(rootId));

    public Task<IReadOnlyList<Post>> GetThreadPostsAsync(string rootId, CancellationToken ct) =>
        Authorized<IReadOnlyList<Post>>($"GetThreadPosts {rootId}", ct, () => [.. Posts.Where(p => p.Id == rootId || p.RootId == rootId).OrderBy(p => p.CreateAt)]);

    public Task<bool> IsCollapsedThreadsOnAsync(CancellationToken ct) => Authorized("GetCollapsedThreads", ct, () => CollapsedThreads);

    public Task<int> GetChannelMemberCountAsync(string channelId, CancellationToken ct) =>
        Authorized($"GetMemberCount {channelId}", ct, () => MemberCounts.GetValueOrDefault(channelId, 10));

    public Task<bool> SaveFileAsync(string fileId, Stream destination, CancellationToken ct) =>
        Authorized($"SaveFile {fileId}", ct, () => true);

    public Task<Post?> GetPostAsync(string postId, CancellationToken ct) =>
        Authorized($"GetPost {postId}", ct, () => Posts.FirstOrDefault(p => p.Id == postId));

    public Task<ChannelMember?> GetMyChannelMemberAsync(string channelId, CancellationToken ct) =>
        Authorized($"GetMember {channelId}", ct, () => Members.FirstOrDefault(m => m.ChannelId == channelId));

    public Task<Post?> GetPostAfterAsync(string channelId, string postId, bool collapsedThreads, CancellationToken ct) =>
        Authorized($"GetPostAfter {channelId} {postId}", ct, () =>
        {
            var after = Posts.Single(p => p.Id == postId).CreateAt;
            return Posts.Where(p => p.ChannelId == channelId && p.CreateAt > after && !(collapsedThreads && p.RootId.Length > 0)).MinBy(p => p.CreateAt);
        });

    public Task<bool> ViewChannelAsync(string channelId, CancellationToken ct) => ChangeAsync($"ViewChannel {channelId}", ct);

    public Task<bool> SetPostUnreadAsync(string postId, CancellationToken ct) => ChangeAsync($"SetPostUnread {postId}", ct);

    public Task<bool> SetThreadReadAsync(string teamId, string rootId, long timestamp, CancellationToken ct) =>
        ChangeAsync($"SetThreadRead {teamId} {rootId} {timestamp}", ct);

    public Task<bool> SetThreadUnreadAsync(string teamId, string rootId, string postId, CancellationToken ct) =>
        ChangeAsync($"SetThreadUnread {teamId} {rootId} {postId}", ct);

    private Task<bool> ChangeAsync(string call, CancellationToken ct) => Authorized(call, ct, () => !Refused.Contains(call));

    private Task<T> Authorized<T>(string call, CancellationToken ct, Func<T> answer)
    {
        Record(call);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Token is null || !_validTokens.Contains(Token) || AlwaysUnauthorized.Contains(call)) throw new MattermostUnauthorizedException();
        }

        if (Errors.TryGetValue(call, out var error)) throw error;

        return Task.FromResult(answer());
    }

    private void Record(string call)
    {
        lock (_gate) _calls.Add(call);
    }
}
