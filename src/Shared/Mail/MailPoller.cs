using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail;

/// <param name="OpenUri">通知的「打開網頁」要開的網址。</param>
internal sealed record MailSettings(string Account, IReadOnlyCollection<string> SkippedFolders, Uri OpenUri)
{
    public FolderRules Folders { get; init; } = FolderRules.Default;

    /// <summary>每封信的網址不一樣時用這個，第二個參數是不是垃圾郵件。null 代表都用 <see cref="OpenUri"/>。</summary>
    public Func<MailSummary, bool, Uri>? OpenUriOf { get; init; }

    /// <summary>收件匣裡，在 Gmail 這幾個分頁的信不跳，例如 promotions。</summary>
    public IReadOnlyList<string> SkippedTabs { get; init; } = [];

    /// <summary>垃圾郵件也要跳。</summary>
    public bool IncludesJunk { get; init; }

    public Uri OpenUriFor(MailSummary mail, bool isJunk) => OpenUriOf?.Invoke(mail, isJunk) ?? OpenUri;
}

/// <summary>查一輪：讀新信、決定哪些要跳、收掉在別的地方處理過的。不存狀態，上一輪的位置全在 checkpoint 裡。</summary>
internal sealed class MailPoller(IMailServer server, MailSettings settings, TimeProvider time, Action<string> log)
{
    public const int MaxNewPerFolder = 200;

    private sealed record FoundMail(NotificationItem Item, DateTimeOffset ReceivedAt, TrackedMail Tracked, string? Hash, string? MessageId, bool IsJunk);

    /// <summary>這一輪的第一個指令（列資料夾）成功時呼叫。插件靠它判斷沿用的連線是不是一開始就斷了。</summary>
    public Action? OnListed { get; init; }

    /// <summary>一輪的內文合計最多抓幾個 bytes。測試才改。</summary>
    internal long MaxRoundBytes { get; init; } = MailContent.MaxRoundBytes;

    public async Task<PollResult> PollAsync(string? checkpoint, CancellationToken ct)
    {
        var all = await server.ListFoldersAsync(ct);
        OnListed?.Invoke();

        // 同一封信在好幾個資料夾時只跳先查到的，分頁也只看收件匣，所以收件匣要最先查
        List<MailFolder> watched = [.. FolderSelection.Watched(all, settings.SkippedFolders, settings.Folders).OrderByDescending(f => f.Role == FolderRole.Inbox)];
        var junk = settings.IncludesJunk ? FolderSelection.Junk(all, settings.Folders) : null;
        if (junk is not null) watched.Add(junk);

        var now = time.GetUtcNow();
        var previous = Checkpoint.Parse(checkpoint);
        var positions = new Dictionary<string, FolderPosition>();

        if (previous is null)
        {
            foreach (var folder in watched)
            {
                if (await PositionOfAsync(folder, all, ct) is { } position) positions[folder.FullName] = position;
            }

            return new PollResult(new Checkpoint(now, positions, [], []).Serialize(), []);
        }

        var context = new RuleContext(settings.Account, now, previous.LastPollAt, previous.RecentMessageIdHashes.ToHashSet());
        var found = new List<FoundMail>();
        var skippedHashes = new List<string>();
        var hashesThisPoll = new HashSet<string>();

        // 復原通知時移回來的信，在原本的資料夾是新的編號，不是新信
        var movedHere = previous.Moves.Select(m => m.At).ToHashSet();
        var unavailable = new HashSet<string>();

        foreach (var folder in watched)
        {
            previous.Folders.TryGetValue(folder.FullName, out var last);
            var isJunk = folder == junk;
            var path = FolderSelection.DisplayPath(folder, all);

            var position = await PositionOfAsync(folder, all, ct);
            if (position is null)
            {
                unavailable.Add(folder.FullName);
                // 下一輪從上次的位置接著讀，1 小時內到的信不會漏
                // 超過 1 小時才又打得開的話，那些信會被當成搬來的舊信跳過
                if (last is not null) positions[folder.FullName] = last;
                continue;
            }

            var from = last?.UidNext ?? 1;
            if (last is not null && last.UidValidity != position.UidValidity)
            {
                log($"{path}：資料夾重建過，當成新的資料夾");
                from = 1;
            }

            var next = last is not null && last.UidValidity == position.UidValidity ? Math.Max(last.UidNext, position.UidNext) : position.UidNext;
            if (position.UidNext <= from)
            {
                positions[folder.FullName] = new FolderPosition(position.UidValidity, next);
                continue;
            }

            IReadOnlyList<MailSummary> mails;
            try
            {
                mails = await server.FetchNewAsync(folder.FullName, from, MaxNewPerFolder, ct);
            }
            catch (FolderUnavailableException e)
            {
                ThrowIfInbox(folder, e);
                log($"{path}：資料夾打不開，這一輪跳過");
                unavailable.Add(folder.FullName);
                if (last is not null) positions[folder.FullName] = last;
                continue;
            }

            if (mails.Count >= MaxNewPerFolder && mails[0].Uid > from)
            {
                // UID 中間可能有刪掉的空號，所以只能說最多
                log($"{path}：新信超過 {MaxNewPerFolder} 封，只看最新的 {MaxNewPerFolder} 封，跳過較舊的最多 {mails[0].Uid - from} 封");
            }

            var fresh = new List<FoundMail>();
            var (moved, tooOld) = (0, 0);
            foreach (var mail in mails)
            {
                var tracked = new TrackedMail(folder.FullName, position.UidValidity, mail.Uid);
                if (movedHere.Contains(tracked)) continue;

                var reason = MailRules.Check(mail, isJunk ? context with { IsJunk = true } : context);
                var hash = MailRules.HashMessageId(mail.MessageId);

                // 過濾規則把同一封信複製到兩個資料夾時，只跳先查到的
                if (reason is null && hash is not null && !hashesThisPoll.Add(hash)) reason = SkipReason.AlreadyNotified;

                switch (reason)
                {
                    case null:
                        var item = MailNotifications.Create(tracked.Id, mail, settings.OpenUriFor(mail, isJunk), isJunk);
                        fresh.Add(new FoundMail(item, mail.ReceivedAt, tracked, hash, mail.MessageId, isJunk));
                        break;
                    case SkipReason.MovedOld or SkipReason.AlreadyNotified:
                        moved++;
                        break;
                    case SkipReason.TooOld:
                        tooOld++;
                        break;
                }
            }

            if (moved > 0) log($"{path}：跳過 {moved} 封搬來的舊信");
            if (tooOld > 0) log($"{path}：跳過 {tooOld} 封 30 天前的信");

            if (folder.Role == FolderRole.Inbox && settings.SkippedTabs.Count > 0 && fresh.Count > 0)
            {
                if (await server.FindInTabsAsync(folder.FullName, [.. fresh.Select(f => f.Tracked.Uid)], settings.SkippedTabs, ct) is { } inTabs)
                {
                    // 記住這幾封，在標籤裡看到時才不會又跳出來
                    skippedHashes.AddRange(fresh.Where(f => inTabs.Contains(f.Tracked.Uid)).Select(f => f.Hash).OfType<string>());
                    var skipped = fresh.RemoveAll(f => inTabs.Contains(f.Tracked.Uid));
                    if (skipped > 0) log($"{path}：跳過 {skipped} 封不用跳通知的分頁");
                }
                else
                {
                    log($"{path}：問不到信在哪個分頁，全部照跳");
                }
            }

            found.AddRange(fresh);

            // FETCH 和 STATUS 之間才到的信也讀到了，位置要跟著往後，不然下一輪會再跳一次
            var fetchedNext = mails.Count > 0 ? mails[^1].Uid + 1 : 0;
            positions[folder.FullName] = new FolderPosition(position.UidValidity, Math.Max(next, fetchedNext));
        }

        var (kept, readElsewhere, deletedElsewhere) = await CheckTrackedAsync(previous, watched, unavailable, ct);
        var contents = await LoadContentsAsync(found, ct);
        var sorted = found
            .Select(f => contents.TryGetValue(f.Tracked.Id, out var content) ? f with { Item = MailNotifications.WithContent(f.Item, content.Content, content.PlainText) } : f)
            .OrderBy(f => f.ReceivedAt)
            .ToList();

        var result = new Checkpoint(
            now,
            positions,
            [.. kept, .. sorted.Select(f => f.Tracked)],
            [.. previous.RecentMessageIdHashes, .. skippedHashes, .. sorted.Select(f => f.Hash).OfType<string>()])
        {
            Moves = previous.Moves,
            Cleared = previous.Cleared,
        };
        return new PollResult(result.Serialize(), [.. sorted.Select(f => f.Item)]) { ReadElsewhere = readElsewhere, DeletedElsewhere = deletedElsewhere };
    }

    // 只抓要跳的信。抓不到或轉不出來的那一封不帶內文，其他照常
    private async Task<Dictionary<string, MailBody>> LoadContentsAsync(IReadOnlyList<FoundMail> mails, CancellationToken ct)
    {
        var contents = new Dictionary<string, MailBody>();
        var maxBytes = mails.Count <= MailContent.ManyMails ? MailContent.NormalBytes : MailContent.CatchUpBytes;
        var (used, unreadable, unconvertible) = (0L, 0, 0);
        foreach (var group in mails.GroupBy(m => m.Tracked.Folder))
        {
            var structures = await server.GetStructuresAsync(group.Key, [.. group.Select(m => m.Tracked.Uid)], ct);
            foreach (var (mail, messageId, isJunk) in group.Select(m => (m.Tracked, m.MessageId, m.IsJunk)))
            {
                if (structures is null || !structures.TryGetValue(mail.Uid, out var structure))
                {
                    unreadable++;
                    continue;
                }

                FetchedText? text = null;
                if (structure.Text is { } part)
                {
                    // 抓之前不知道多大，用每封的上限算，合計才不會超過
                    if (used + maxBytes > MaxRoundBytes) continue;
                    text = await server.FetchTextAsync(mail.Folder, mail.Uid, part, maxBytes, ct);
                    if (text is null)
                    {
                        unreadable++;
                        continue;
                    }

                    used += text.Bytes;
                }

                try
                {
                    if (MailContent.Create(structure, text, mail, messageId, isJunk) is { } content) contents[mail.Id] = content;
                }
                catch (FormatException)
                {
                    unconvertible++;
                }
                // 內文長什麼樣子由寄信的人決定。讓整輪失敗的話，之後每一輪都碰到同一封，從此收不到通知
                catch (Exception ex)
                {
                    unconvertible++;
                    log($"轉換內文時發生沒有預期的錯誤：{ex.GetType().Name}");
                }
            }
        }

        if (unreadable > 0) log($"{unreadable} 封信的內文讀不到");
        if (unconvertible > 0) log($"{unconvertible} 封信的內文轉不出來");
        return contents;
    }

    // 自建資料夾打不開回傳 null，收件夾打不開就整輪失敗
    private async Task<FolderPosition?> PositionOfAsync(MailFolder folder, IReadOnlyList<MailFolder> all, CancellationToken ct)
    {
        try
        {
            return await server.GetPositionAsync(folder.FullName, ct);
        }
        catch (FolderUnavailableException e)
        {
            ThrowIfInbox(folder, e);
            log($"{FolderSelection.DisplayPath(folder, all)}：資料夾打不開，這一輪跳過");
            return null;
        }
    }

    private static void ThrowIfInbox(MailFolder folder, FolderUnavailableException error)
    {
        if (folder.Role == FolderRole.Inbox) throw new PluginUnreachableException(MailErrors.InboxRefused(error), error);
    }

    private async Task<(List<TrackedMail> Kept, List<string> ReadElsewhere, List<string> DeletedElsewhere)> CheckTrackedAsync(
        Checkpoint previous, IReadOnlyList<MailFolder> watched, IReadOnlySet<string> unavailable, CancellationToken ct)
    {
        // 移到資源回收筒又移回來的信，編號和通知的識別碼不一樣
        var tracked = previous.Unread.Select(mail => (Mail: mail, At: previous.LocationOf(mail))).ToList();
        var watchedNames = watched.Select(f => f.FullName).ToHashSet();
        var unopened = new HashSet<string>(unavailable);
        var states = new Dictionary<string, FolderStates>();
        foreach (var group in tracked.GroupBy(t => t.At.Folder))
        {
            // 不在這次要查的清單（被刪、被改名、使用者剛勾成不用跳通知）就不問主機，下面當成讀過
            if (!watchedNames.Contains(group.Key) || unopened.Contains(group.Key)) continue;

            var folderStates = await server.GetStatesAsync(group.Key, [.. group.Select(t => t.At.Uid).Distinct()], ct);
            if (folderStates is null) unopened.Add(group.Key);
            else states[group.Key] = folderStates;
        }

        // 照原本的順序走，checkpoint 超過上限時留下的才會是最新的
        var kept = new List<TrackedMail>();
        var readElsewhere = new List<string>();
        var deletedElsewhere = new List<string>();
        foreach (var (mail, at) in tracked)
        {
            if (!watchedNames.Contains(at.Folder))
            {
                readElsewhere.Add(mail.Id);
                continue;
            }

            // 資料夾還在清單上、只是這一輪打不開：信可能還沒處理，先留著，打得開的那一輪再確認
            if (unopened.Contains(at.Folder))
            {
                kept.Add(mail);
                continue;
            }

            // 信被搬走或主機上不存在，Desk Notifier 裡的通知就永久刪除
            if (!states.TryGetValue(at.Folder, out var folder)
                || folder.UidValidity != at.UidValidity
                || !folder.States.TryGetValue(at.Uid, out var state)
                || state.IsDeleted)
                deletedElsewhere.Add(mail.Id);
            else if (state.IsSeen) readElsewhere.Add(mail.Id);
            else kept.Add(mail);
        }

        return (kept, readElsewhere, deletedElsewhere);
    }
}
