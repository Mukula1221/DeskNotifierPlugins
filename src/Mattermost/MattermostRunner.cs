using System.Net.WebSockets;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Events;
using DeskNotifier.Plugins.Mattermost.Rules;
using DeskNotifier.PluginSdk;
using Channel = DeskNotifier.Plugins.Mattermost.Api.Channel;
using ThreadState = DeskNotifier.Plugins.Mattermost.Api.ThreadState;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>
/// 一次 <c>RunAsync</c> 要做的事：登入、連即時事件、補漏、即時跳通知、在網頁看過就收回、停止時登出。順序見設計文件第 8 節。
/// 一個物件只給一次執行用，所以這次執行的狀態直接放在欄位。
/// </summary>
internal sealed class MattermostRunner(IMattermostApi api, IEventStream events, TokenCache tokens, TimeProvider time, UnsyncedReadChanges? unsynced = null)
{
    private const string Rejected401 = "主機拒絕了要求（HTTP 401）";

    // 主機的 MaxNotificationsPerChannel 預設值，用戶端讀不到實際設定（筆記第 1 題）
    private const int ChannelWideMemberLimit = 1000;

    // 和「通知」清單保留沒看過的通知的天數一樣（設計文件第 8 節）
    private static readonly TimeSpan CatchUpLimit = TimeSpan.FromDays(30);

    // 主程式最多等 10 秒，登出不能把時間用完
    private static readonly TimeSpan SignOutLimit = TimeSpan.FromSeconds(3);

    // 撤銷登入後舊連線可能不再推事件，沒事件就不會呼叫 REST、發現不了 token 失效，所以閒置這麼久就主動確認一次
    private static readonly TimeSpan IdleCheckAfter = TimeSpan.FromMinutes(5);

    // 自己標成看過之後，主機馬上會推「頻道看過了」。這麼久都沒推，就不是那一次的了
    private static readonly TimeSpan OwnReadPointLimit = TimeSpan.FromMinutes(1);

    // 補漏和即時都會收到同一則，處理過的不再處理
    private readonly HashSet<string> _handled = [];
    private readonly Dictionary<string, User> _users = [];
    private readonly Dictionary<string, int> _memberCounts = [];
    private readonly Dictionary<string, bool> _participated = [];
    private readonly Dictionary<string, (long Until, DateTimeOffset SetAt)> _ownReadPoints = [];
    private readonly UnsyncedReadChanges _unsynced = unsynced ?? new();

    private IPluginContext _context = null!;
    private string _account = "";
    private string _password = "";
    private bool _threadRepliesEnabled;
    private bool _syncRead;
    private HashSet<string> _quietChannels = [];
    private NotifyLevel _notifyLevel;
    private Checkpoint? _checkpoint;

    private Me _me = null!;
    private bool _collapsedThreads;
    private Dictionary<string, Channel> _channels = [];
    private Dictionary<string, ChannelMember> _members = [];
    private IReadOnlyList<Team> _teams = [];

    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        _context = context;
        _account = context.Values.Text("account");
        _password = context.Values.Secret("password") ?? "";
        _threadRepliesEnabled = context.Values.Toggle("threads");
        _syncRead = context.Values.Toggle("syncRead");
        // 關掉之後再打開，不能把關掉前留下的同步出去
        if (!_syncRead) _unsynced.Clear();
        _quietChannels = [.. context.Values.List("quietChannels")];
        _notifyLevel = NotifyLevels.Parse(context.Values.Text("notify"));
        _checkpoint = Checkpoint.TryParse(context.LoadCheckpoint());

        try
        {
            await SignInAsync(ct);
            var rejectedBeforeHello = false;
            while (true)
            {
                var end = await ListenAsync(ct);
                if (end == ListenEnd.SignedInAgain)
                {
                    rejectedBeforeHello = false;
                    continue;
                }

                var gotHello = end == ListenEnd.RejectedAfterHello;
                // 用密碼重新登入後，新的 token 連線還是被拒，不要一直重試
                // 密碼剛剛才登入成功，這次被拒和密碼無關，不能讓主程式以為密碼錯了而停止重試
                if (!gotHello && rejectedBeforeHello) throw new PluginUnreachableException(Rejected401);

                rejectedBeforeHello = !gotHello;
                await SignInAgainAsync(ct);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // 主程式停止和電腦睡眠都是取消 ct，分不出會不會再執行，所以每次都登出（設計文件第 8 節）
            await SignOutAsync();
            ct.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task SignInAsync(CancellationToken ct)
    {
        if (tokens.Get(api.Server, _account) is { } cached)
        {
            api.Token = cached;
            try
            {
                _me = await api.GetMeAsync(ct);
                return;
            }
            catch (MattermostUnauthorizedException)
            {
                tokens.Remove(api.Server, _account, cached);
            }
        }

        await SignInWithPasswordAsync(ct);
    }

    private async Task SignInAgainAsync(CancellationToken ct)
    {
        if (api.Token is { } rejected) tokens.Remove(api.Server, _account, rejected);
        await SignInWithPasswordAsync(ct);
    }

    private async Task SignInWithPasswordAsync(CancellationToken ct)
    {
        api.Token = null;
        _me = await api.SignInAsync(_account, _password, ct);
        tokens.Set(api.Server, _account, api.Token!);
    }

    private async Task SignOutAsync()
    {
        if (api.Token is null) return;
        tokens.Remove(api.Server, _account, api.Token);

        // 不能用已經取消的 ct，不然請求馬上被取消，主機上的登入會留著
        using var limit = new CancellationTokenSource(SignOutLimit, time);
        try
        {
            await api.SignOutAsync(limit.Token);
        }
        catch (Exception ex)
        {
            // 停止不能因為登出失敗而失敗，主機上的登入會自己過期
            _context.Log($"登出沒有成功：{ex.GetType().Name}");
        }
    }

    // 任何呼叫回 401：token 在執行中失效，用密碼重新登入一次，再做一次剛才的呼叫
    private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call(ct);
        }
        catch (MattermostUnauthorizedException)
        {
            await SignInAgainAsync(ct);
            try
            {
                return await call(ct);
            }
            catch (MattermostUnauthorizedException)
            {
                // 密碼剛剛才登入成功，這次的 401 和密碼無關，不能讓主程式以為密碼錯了而停止重試
                throw new PluginUnreachableException(Rejected401);
            }
        }
    }

    /// <summary>連上、補漏，接著處理即時事件，直到主機拒絕連線的認證，或 REST 那邊已經換了新的 token。</summary>
    private async Task<ListenEnd> ListenAsync(CancellationToken ct)
    {
        // 補漏的時候也要一直讀，不然 VPN 斷線偵測會逾時，主機也可能因為送不出去而踢掉連線。收到的先放著，補完再處理
        var queue = System.Threading.Channels.Channel.CreateUnbounded<ServerEvent>(new UnboundedChannelOptions { SingleReader = true });

        // 上一次連線沒處理到的已讀變動比這次收到的都早，排在最前面
        if (_syncRead && _unsynced.TakeAll() is { Count: > 0 } left) queue.Writer.TryWrite(new ReadChangesArrived(left));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var streamToken = api.Token!;
        var pump = PumpAsync(streamToken, queue.Writer, stop.Token);

        // 在工具標的已讀、未讀放進同一個佇列，和主機的事件照順序處理
        var readChanges = _syncRead ? ForwardReadChangesAsync(queue.Writer, stop.Token) : Task.CompletedTask;
        var early = new List<ServerEvent>();
        var earlyHandled = 0;
        try
        {
            while (true)
            {
                var next = await queue.Reader.ReadAsync(ct);
                if (next is Unauthorized) return ListenEnd.RejectedBeforeHello;
                if (next is Hello) break;
                if (next is StreamFailed failed) throw Translate(failed.Error);
                early.Add(next);
            }

            _context.ReportConnected();
            await CatchUpAsync(ct);

            // CallAsync 重新登入只換了 REST 的 token。主機撤銷舊登入後，舊連線可能不斷線、只是不再推事件（未查證），所以要用新的 token 重連
            // 佇列裡還沒處理的主機事件直接丟掉：重連後的補漏會找回來，已經處理過的有 _handled 擋。已讀變動補漏找不回來，結束時另外留著
            if (api.Token != streamToken) return ListenEnd.SignedInAgain;
            while (earlyHandled < early.Count)
            {
                await HandleAsync(early[earlyHandled++], ct);
                if (api.Token != streamToken) return ListenEnd.SignedInAgain;
            }

            while (true)
            {
                if (await ReadOrIdleAsync(queue.Reader, ct) is { } next)
                {
                    if (next is Unauthorized) return ListenEnd.RejectedAfterHello;
                    await HandleAsync(next, ct);
                }
                else
                {
                    await CallAsync(api.GetMeAsync, ct);
                }

                if (api.Token != streamToken) return ListenEnd.SignedInAgain;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await pump;
            await readChanges;
            KeepUnhandledReadChanges(early.Skip(earlyHandled), queue.Reader);
        }
    }

    // 正在處理的那一批算處理過，不然同一批一直讓連線失敗，就會一直重來
    private void KeepUnhandledReadChanges(IEnumerable<ServerEvent> notHandled, ChannelReader<ServerEvent> queue)
    {
        var left = notHandled.ToList();
        while (queue.TryRead(out var next)) left.Add(next);
        _unsynced.Keep(left.OfType<ReadChangesArrived>().SelectMany(arrived => arrived.Changes));
    }

    private async Task ForwardReadChangesAsync(ChannelWriter<ServerEvent> writer, CancellationToken ct)
    {
        var reader = _context.ReadChanges;
        try
        {
            while (await reader.WaitToReadAsync(ct))
            {
                var changes = new List<ReadChange>();
                while (reader.TryRead(out var change)) changes.Add(change);
                if (changes.Count > 0) writer.TryWrite(new ReadChangesArrived(changes));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 這次連線結束了。還沒拿的留在 ReadChanges，下次連上再拿
        }
    }

    /// <returns>下一個事件。超過 <see cref="IdleCheckAfter"/> 都沒有事件時回傳 null。</returns>
    private async Task<ServerEvent?> ReadOrIdleAsync(ChannelReader<ServerEvent> reader, CancellationToken ct)
    {
        using var idle = new CancellationTokenSource(IdleCheckAfter, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, idle.Token);
        try
        {
            // 取消 Channel 的 ReadAsync 不會拿走事件，下次讀還在
            return await reader.ReadAsync(either.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task PumpAsync(string token, ChannelWriter<ServerEvent> writer, CancellationToken ct)
    {
        try
        {
            await foreach (var serverEvent in events.ListenAsync(api.Server, token, ct))
            {
                writer.TryWrite(serverEvent);
            }

            // IEventStream 約定只有取消才會正常結束，沒取消就結束當成斷線
            if (!ct.IsCancellationRequested) writer.TryWrite(new StreamFailed(new WebSocketException("連線結束了")));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            writer.TryWrite(new StreamFailed(ex));
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // 是我們自己停掉連線，關閉時的例外不代表出錯
        }
    }

    private static Exception Translate(Exception error)
    {
        if (error is PluginUnreachableException or PluginSignInException) return error;
        if (MattermostErrors.Describe(error) is { } reason) return new PluginUnreachableException(reason, error);

        // 不認得的例外是程式的 bug，照原樣往上拋，保留原本的堆疊
        ExceptionDispatchInfo.Throw(error);
        return error;
    }

    private async Task CatchUpAsync(CancellationToken ct)
    {
        _collapsedThreads = await CallAsync(api.IsCollapsedThreadsOnAsync, ct);
        _members = ToDictionary(await CallAsync(api.GetMyChannelMembersAsync, ct), m => m.ChannelId);
        _channels = ToDictionary(await CallAsync(api.GetMyChannelsAsync, ct), c => c.Id);
        _teams = await CallAsync(api.GetTeamsAsync, ct);

        // 頻道清單是 Hello 之後才查的，比清單裡最新一則還新的訊息一定也在佇列裡。用伺服器的時間，不受本機時鐘快慢影響
        var newestInSnapshot = _channels.Count > 0 ? _channels.Values.Max(c => c.LastPostAt) : (long?)null;
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();
        if (_checkpoint is null)
        {
            // 第一次從現在開始算，原本就沒讀的舊訊息不跳（設計文件第 6 節第 5 條）。一個頻道都沒有時只能用本機時間
            _checkpoint = new Checkpoint(newestInSnapshot ?? now, []);
        }
        else
        {
            // 補漏期間討論串的已讀時間不會變，同一串只查一次
            var threads = new Dictionary<string, ThreadState?>();
            await MarkPreviouslySentAsReadAsync(threads, ct);
            await PublishMissedAsync(now, newestInSnapshot ?? long.MinValue, threads, ct);
        }

        _context.SaveCheckpoint(_checkpoint.Serialize());
        _context.CatchUpFinished();
    }

    private async Task MarkPreviouslySentAsReadAsync(Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        foreach (var entry in _checkpoint!.Unread.ToList())
        {
            // 已經退出或被移出的頻道查不到已讀時間，查討論串也可能被拒。留著永遠收不回，所以直接收回、不問主機
            if (!_members.ContainsKey(entry.ChannelId) || await IsViewedAsync(entry.ChannelId, entry.RootId, entry.CreateAt, threads, ct))
            {
                _context.MarkRead(entry.PostId);
                _checkpoint = _checkpoint.WithoutUnread(entry.PostId);
            }
        }
    }

    private async Task PublishMissedAsync(long now, long newestInSnapshot, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        var since = Math.Max(_checkpoint!.LastPostAt, now - (long)CatchUpLimit.TotalMilliseconds);
        var newest = _checkpoint.LastPostAt;
        var missed = new List<(Post Post, Channel Channel, MessageCategory Category)>();
        foreach (var channel in _channels.Values.Where(c => c.LastPostAt > since))
        {
            foreach (var post in await CallAsync(t => api.GetPostsSinceAsync(channel.Id, since, t), ct))
            {
                // 比頻道清單新的訊息，別的頻道可能也有同時間的還在佇列裡沒處理。checkpoint 推過去的話，處理到一半中斷，
                // 下次補漏就不會查那個頻道，那則永遠漏掉。這種留給佇列處理時再推，寧可下次重送（主程式會擋掉重複的）
                if (post.CreateAt <= newestInSnapshot) newest = Math.Max(newest, post.CreateAt);
                if (!_handled.Add(post.Id)) continue;
                if (await IsViewedAsync(channel.Id, post.RootId, post.CreateAt, threads, ct)) continue;

                var facts = await FactsAsync(post, channel, followers: [], threads, ct);
                if (MessageClassifier.Classify(facts) is { } category) missed.Add((post, channel, category));
            }
        }

        foreach (var (post, channel, category) in missed.OrderBy(m => m.Post.CreateAt))
        {
            // 補漏沒有事件裡的 @帳號 可以當備用，查不到寄件人就寫「有人」
            await PublishAsync(post, channel, category, senderFallback: null, isCatchUp: true, ct);
        }

        _checkpoint = _checkpoint with { LastPostAt = newest };
    }

    private async Task HandleAsync(ServerEvent serverEvent, CancellationToken ct)
    {
        switch (serverEvent)
        {
            case Posted posted:
                await HandlePostedAsync(posted, ct);
                break;
            case ChannelsViewed viewed:
            {
                // 開了收合回覆時，回覆不出現在頻道裡，打開頻道不算看過回覆，要等 ThreadViewed（筆記第 5 題）
                var times = WithOwnReadPoints(viewed.ChannelTimes);
                MarkViewed(u => times.TryGetValue(u.ChannelId, out var at) && u.CreateAt <= at && !(_collapsedThreads && u.RootId.Length > 0));
                break;
            }
            case ReadChangesArrived arrived:
                await SyncReadAsync(arrived.Changes, ct);
                break;
            case ThreadViewed thread:
                MarkViewed(u => u.RootId == thread.RootId && u.CreateAt <= thread.Timestamp);
                break;
            case AllThreadsViewed all:
                MarkViewed(u => u.RootId.Length > 0 && IsInScope(all, u.ChannelId) && (all.Timestamp is not { } at || u.CreateAt <= at));
                break;
            case PostDeleted deleted:
                HandleDeleted(deleted);
                break;
            // user_updated 會推給所有人，只看自己的
            case SettingsChanged changed when changed.UserId is null || changed.UserId == _me.Id:
                _me = await CallAsync(api.GetMeAsync, ct);
                _members = ToDictionary(await CallAsync(api.GetMyChannelMembersAsync, ct), m => m.ChannelId);
                _collapsedThreads = await CallAsync(api.IsCollapsedThreadsOnAsync, ct);
                break;
            case UnreadableEvent:
                _context.Log("看不懂的事件");
                break;
            case StreamFailed failed:
                throw Translate(failed.Error);
        }
    }

    private async Task HandlePostedAsync(Posted posted, CancellationToken ct)
    {
        var post = posted.Post;
        if (IsMine(post)) _participated[post.RootId.Length > 0 ? post.RootId : post.Id] = true;
        if (!_handled.Add(post.Id))
        {
            // 補漏處理過、但比頻道清單新的訊息，補漏沒把 checkpoint 推過去，輪到它時才推
            if (post.CreateAt > _checkpoint!.LastPostAt)
            {
                _checkpoint = _checkpoint with { LastPostAt = post.CreateAt };
                _context.SaveCheckpoint(_checkpoint.Serialize());
            }

            return;
        }

        var channel = ChannelOf(posted);
        var facts = await FactsAsync(post, channel, posted.Followers, [], ct);
        LogIfServerDisagrees(posted, facts);

        if (MessageClassifier.Classify(facts) is { } category)
        {
            await PublishAsync(post, channel, category, posted.SenderName.StartsWith('@') ? posted.SenderName[1..] : posted.SenderName, isCatchUp: false, ct);
        }

        // 不跳的也要往前推，不然下次補漏又要查一次
        _checkpoint = _checkpoint! with { LastPostAt = Math.Max(_checkpoint.LastPostAt, post.CreateAt) };
        _context.SaveCheckpoint(_checkpoint.Serialize());
    }

    private void HandleDeleted(PostDeleted deleted)
    {
        // 沒有識別碼的話，下面會把所有不是回覆的都當成這一則的回覆收回
        if (deleted.PostId.Length == 0) return;

        _context.MarkDeleted(deleted.PostId);

        // 刪掉討論串第一則時，主機連回覆一起刪，但只推第一則（筆記第 5 題）
        var gone = _checkpoint!.Unread
            .Where(u => u.PostId == deleted.PostId || (deleted.RootId.Length == 0 && u.RootId == deleted.PostId))
            .ToList();
        if (gone.Count == 0) return;

        foreach (var entry in gone)
        {
            if (entry.PostId != deleted.PostId) _context.MarkDeleted(entry.PostId);
            _checkpoint = _checkpoint.WithoutUnread(entry.PostId);
        }

        _context.SaveCheckpoint(_checkpoint.Serialize());
    }

    private void MarkViewed(Func<UnreadEntry, bool> isViewed)
    {
        var viewed = _checkpoint!.Unread.Where(isViewed).ToList();
        if (viewed.Count == 0) return;

        foreach (var entry in viewed)
        {
            _context.MarkRead(entry.PostId);
            _checkpoint = _checkpoint.WithoutUnread(entry.PostId);
        }

        _context.SaveCheckpoint(_checkpoint.Serialize());
    }

    // 有頻道就是那個頻道的討論串，沒有就是整個團隊（筆記第 3 題的表）。
    // 團隊範圍也包含私訊、群組私訊：主機 MarkAllAsReadByTeam 的條件是 ThreadTeamId = 團隊 OR ThreadTeamId = ''
    private bool IsInScope(AllThreadsViewed all, string channelId) =>
        all.ChannelId.Length > 0
            ? channelId == all.ChannelId
            : all.TeamId.Length > 0 && _channels.TryGetValue(channelId, out var channel) && (channel.TeamId == all.TeamId || channel.TeamId.Length == 0);

    private async Task PublishAsync(Post post, Channel channel, MessageCategory category, string? senderFallback, bool isCatchUp, CancellationToken ct)
    {
        var sender = NotificationFactory.SenderName(await FindUserAsync(post.UserId, ct), senderFallback);
        _context.Publish(Describe(post, channel, category, sender, isCatchUp));
        _checkpoint = _checkpoint!.WithUnread(new UnreadEntry(post.Id, post.ChannelId, post.RootId, post.CreateAt));
    }

    // 內容長什麼樣子由發訊息的人決定。讓整次執行失敗的話，重新連線補漏又會碰到同一則，從此收不到通知
    private NotificationItem Describe(Post post, Channel channel, MessageCategory category, string sender, bool isCatchUp)
    {
        var openUri = OpenUri(channel, post.Id);
        try
        {
            return NotificationFactory.Create(post, channel, category, sender, openUri, isCatchUp, file => new Uri(api.Server, $"api/v4/files/{Uri.EscapeDataString(file.Id)}"));
        }
        catch (Exception ex)
        {
            _context.Log($"訊息 {post.Id} 的內容轉不出來，通知不帶內文：{ex.GetType().Name}");
            return NotificationFactory.WithoutContent(post, channel, category, sender, openUri, isCatchUp);
        }
    }

    private async Task<User?> FindUserAsync(string userId, CancellationToken ct)
    {
        if (_users.TryGetValue(userId, out var cached)) return cached;

        // 查不到（null）時呼叫端改用備用的名稱。不記住，下一則再查一次
        var user = await CallAsync(t => api.GetUserAsync(userId, t), ct);
        if (user is not null) _users[userId] = user;
        return user;
    }

    // 私訊和群組私訊沒有團隊，用第一個團隊（筆記第 7 題）。一個團隊都沒有時只能打開伺服器首頁
    private Uri OpenUri(Channel channel, string postId) =>
        (_teams.FirstOrDefault(t => t.Id == channel.TeamId) ?? _teams.FirstOrDefault()) is { } team
            ? NotificationFactory.OpenUri(api.Server, team.Name, postId)
            : api.Server;

    private Channel ChannelOf(Posted posted)
    {
        if (_channels.TryGetValue(posted.Post.ChannelId, out var known)) return known;

        // 執行中才加入的頻道或新的私訊，開始時查的清單裡沒有
        var channel = new Channel(posted.Post.ChannelId, posted.TeamId, posted.ChannelType, "", posted.ChannelDisplayName, posted.Post.CreateAt);
        _channels[channel.Id] = channel;
        return channel;
    }

    private async Task<MessageFacts> FactsAsync(Post post, Channel channel, IReadOnlyList<string> followers, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        var member = _members.GetValueOrDefault(channel.Id) ?? new ChannelMember(channel.Id, 0, false, "");
        var following = await IsFollowingAsync(post, channel, followers, threads, ct);
        var facts = new MessageFacts(post, channel, member, _me, following, _threadRepliesEnabled, _quietChannels, Level: _notifyLevel);

        // 查人數要多一次 API，只在整個頻道的提及會改變結果時才查
        if (!IsIgnoredAnyway(post) && channel.Type is "O" or "P" && MessageClassifier.ChannelWideMentionDecides(facts))
        {
            facts = facts with { ChannelTooLargeForChannelWide = await MemberCountAsync(channel.Id, ct) >= ChannelWideMemberLimit };
        }

        return facts;
    }

    private async Task<bool> IsFollowingAsync(Post post, Channel channel, IReadOnlyList<string> followers, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        if (post.RootId.Length == 0 || !_threadRepliesEnabled || IsIgnoredAnyway(post)) return false;

        // followers 有自己就一定是追蹤者，沒有不代表沒追蹤（筆記第 4 題）
        if (followers.Contains(_me.Id)) return true;
        if (await ThreadStateAsync(channel.Id, post.RootId, threads, ct) is not null) return true;

        // 主機的 ThreadAutoFollow 關掉時不記追蹤者，用戶端讀不到這個設定。只有收合回覆停用時才關得掉，
        // 所以收合回覆關著時，改看自己有沒有發過第一則或回覆過（筆記第 3 題）
        return !_collapsedThreads && await ParticipatedAsync(post.RootId, ct);
    }

    private async Task<bool> ParticipatedAsync(string rootId, CancellationToken ct)
    {
        if (_participated.TryGetValue(rootId, out var known)) return known;

        var posts = await CallAsync(t => api.GetThreadPostsAsync(rootId, t), ct);
        return _participated[rootId] = posts.Any(IsMine);
    }

    private async Task<bool> IsViewedAsync(string channelId, string rootId, long createAt, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        if (rootId.Length > 0 && _collapsedThreads && await ThreadStateAsync(channelId, rootId, threads, ct) is { } thread)
        {
            return thread.LastViewedAt >= createAt;
        }

        // 沒開收合回覆時回覆出現在頻道裡。沒追蹤的討論串查不到已讀時間，筆記第 3 題建議改看頻道
        return _members.TryGetValue(channelId, out var member) && member.LastViewedAt >= createAt;
    }

    private async Task<ThreadState?> ThreadStateAsync(string channelId, string rootId, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        if (threads.TryGetValue(rootId, out var cached)) return cached;

        var teamId = TeamOf(channelId);
        var state = teamId.Length > 0 ? await CallAsync(t => api.GetThreadAsync(teamId, rootId, t), ct) : null;
        threads[rootId] = state;
        return state;
    }

    // 私訊、群組私訊的討論串沒有團隊，主機不檢查團隊，傳第一個團隊即可（筆記第 3 題）
    private string TeamOf(string channelId) =>
        _channels.TryGetValue(channelId, out var channel) && channel.TeamId.Length > 0 ? channel.TeamId : _teams.FirstOrDefault()?.Id ?? "";

    // 已讀同步的設計「Mattermost」。一則或一個頻道沒改成只寫 log，其他的照做，執行不中斷
    private async Task SyncReadAsync(IReadOnlyList<ReadChange> changes, CancellationToken ct)
    {
        var posts = new Dictionary<string, UnreadEntry>();
        foreach (var postId in changes.Select(c => c.ItemId).Distinct())
        {
            await TrySyncAsync(postId, async () =>
            {
                if (await FindPostAsync(postId, ct) is not { } post) return false;
                posts[postId] = post;
                return true;
            }, ct);
        }

        var threads = new Dictionary<string, ThreadState?>();
        var found = changes.Where(c => posts.ContainsKey(c.ItemId)).Select(c => (posts[c.ItemId], c.IsRead));
        foreach (var target in ReadSync.Decide(found, _collapsedThreads))
        {
            await TrySyncAsync(target.Post.PostId, () => ApplyAsync(target, threads, ct), ct);
        }
    }

    // 不認得的例外往上拋，才不會把程式的 bug 當成連線問題
    private async Task TrySyncAsync(string postId, Func<Task<bool>> sync, CancellationToken ct)
    {
        try
        {
            if (!await sync()) _context.Log($"已讀狀態沒有同步到 Mattermost：訊息 {postId} 找不到或沒有權限");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (e is PluginUnreachableException || MattermostErrors.Describe(e) is not null))
        {
            _context.Log($"已讀狀態沒有同步到 Mattermost：{MattermostErrors.Describe(e) ?? e.Message}");
        }
    }

    // 通知過、還沒讀的就在 checkpoint 裡，不用問主機
    private async Task<UnreadEntry?> FindPostAsync(string postId, CancellationToken ct) =>
        _checkpoint!.Unread.FirstOrDefault(u => u.PostId == postId)
        ?? (await CallAsync(t => api.GetPostAsync(postId, t), ct) is { } post ? new UnreadEntry(post.Id, post.ChannelId, post.RootId, post.CreateAt) : null);

    // 回傳 false 是主機找不到或不讓改。Mattermost 那邊已經是這個狀態就不動，不會把看到的時間往回拉，但還是算改好了
    private async Task<bool> ApplyAsync(ReadTarget target, Dictionary<string, ThreadState?> threads, CancellationToken ct)
    {
        var post = target.Post;
        bool done;
        if (target.InThread)
        {
            var teamId = TeamOf(post.ChannelId);
            if (teamId.Length == 0) return false;

            var viewedAt = (await ThreadStateAsync(post.ChannelId, post.RootId, threads, ct))?.LastViewedAt;
            done = (target.IsRead ? viewedAt >= post.CreateAt : viewedAt < post.CreateAt)
                || (target.IsRead
                    ? await CallAsync(t => api.SetThreadReadAsync(teamId, post.RootId, post.CreateAt, t), ct)
                    : await CallAsync(t => api.SetThreadUnreadAsync(teamId, post.RootId, post.PostId, t), ct));
        }
        else
        {
            if (await CallAsync(t => api.GetMyChannelMemberAsync(post.ChannelId, t), ct) is not { } member) return false;

            done = (target.IsRead ? member.LastViewedAt >= post.CreateAt : member.LastViewedAt < post.CreateAt)
                || (target.IsRead ? await ViewChannelUpToAsync(post, ct) : await CallAsync(t => api.SetPostUnreadAsync(post.PostId, t), ct));
        }

        if (done) WatchAgain(target.MarkedUnread);
        return done;
    }

    // 先標成看過，再從下一則設回未讀，頻道就停在這一則
    private async Task<bool> ViewChannelUpToAsync(UnreadEntry post, CancellationToken ct)
    {
        var next = await CallAsync(t => api.GetPostAfterAsync(post.ChannelId, post.PostId, _collapsedThreads, t), ct);
        if (!await CallAsync(t => api.ViewChannelAsync(post.ChannelId, t), ct)) return false;
        if (next is null) return true;
        if (!await CallAsync(t => api.SetPostUnreadAsync(next.Id, t), ct)) return false;

        // 主機接著推「頻道看過了」，時間是現在。那次改用這一則的時間，後面那則的通知才不會跟著變已讀
        _ownReadPoints[post.ChannelId] = (post.CreateAt, time.GetUtcNow());
        return true;
    }

    // 只用一次
    private IReadOnlyDictionary<string, long> WithOwnReadPoints(IReadOnlyDictionary<string, long> times)
    {
        if (_ownReadPoints.Count == 0) return times;

        var result = new Dictionary<string, long>(times);
        foreach (var (channelId, at) in times)
        {
            if (_ownReadPoints.Remove(channelId, out var own) && time.GetUtcNow() - own.SetAt < OwnReadPointLimit)
            {
                result[channelId] = Math.Min(at, own.Until);
            }
        }

        return result;
    }

    // 標成未讀的放回「通知過、還沒讀」的清單，之後在網頁看過，工具會跟著變已讀
    private void WatchAgain(IReadOnlyList<UnreadEntry> posts)
    {
        var added = posts.Where(p => _checkpoint!.Unread.All(u => u.PostId != p.PostId)).ToList();
        if (added.Count == 0) return;

        foreach (var post in added) _checkpoint = _checkpoint!.WithUnread(post);
        _context.SaveCheckpoint(_checkpoint!.Serialize());
    }

    private async Task<int> MemberCountAsync(string channelId, CancellationToken ct)
    {
        if (_memberCounts.TryGetValue(channelId, out var count)) return count;
        return _memberCounts[channelId] = await CallAsync(t => api.GetChannelMemberCountAsync(channelId, t), ct);
    }

    private void LogIfServerDisagrees(Posted posted, MessageFacts facts)
    {
        var post = posted.Post;

        // 這幾種主機的 mentions 本來就會列入自己或不列入，比了只會一直報不同（筆記第 4 題）：
        // 私訊、群組私訊、系統訊息、自己發的，以及沒開收合回覆時照 comments 設定列入的回覆
        if (facts.Channel.Type is "D" or "G" || post.Type.StartsWith("system_", StringComparison.Ordinal)
            || post.UserId == _me.Id || (post.RootId.Length > 0 && !_collapsedThreads))
        {
            return;
        }

        if (posted.Mentions.Contains(_me.Id) != MessageClassifier.MentionsMe(facts))
        {
            _context.Log($"提到你的判斷和主機不同：{post.Id}");
        }
    }

    // 自己親手發的、系統訊息，不管別的條件都不跳，不用多查 API
    private bool IsIgnoredAnyway(Post post) =>
        IsMine(post) || (post.Type.StartsWith("system_", StringComparison.Ordinal) && post.Type != "system_add_to_channel");

    // 整合程式用自己的帳號發的不算自己發的（設計文件第 6 節第 10 條）
    private bool IsMine(Post post) => post.UserId == _me.Id && !post.FromWebhook;

    // 主機回傳的清單理論上不重複，有重複時留最後一筆，不要因為這樣整個停掉
    private static Dictionary<string, T> ToDictionary<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var result = new Dictionary<string, T>();
        foreach (var item in items) result[key(item)] = item;
        return result;
    }

    private enum ListenEnd
    {
        /// <summary>還沒收到 <see cref="Hello"/> 就被拒絕。</summary>
        RejectedBeforeHello,

        /// <summary>收到 <see cref="Hello"/> 之後才被拒絕。</summary>
        RejectedAfterHello,

        /// <summary>REST 回 401 時已經用密碼重新登入，要用新的 token 重連。</summary>
        SignedInAgain,
    }

    /// <summary>事件串流斷了。放進佇列，等主迴圈讀到才丟出去，事件的順序才不會亂。</summary>
    private sealed record StreamFailed(Exception Error) : ServerEvent;
}
