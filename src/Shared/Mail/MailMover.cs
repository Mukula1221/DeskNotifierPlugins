using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail;

/// <summary>
/// 使用者在工具刪除或復原通知時，把信移到資源回收筒，或移回原本的資料夾（刪除同步的設計第 3 節）。
/// 主機有移動的指令時，同一個資料夾的信一個指令搬完。沒有的話先複製，在目的地找到同一封，才刪原本的。
/// 每做完一步就存檔，斷線之後從那裡接著做。
/// </summary>
/// <param name="save">存檔。丟例外之後，最後存的那一份就是做到哪裡。</param>
internal sealed class MailMover(IMailServer server, Action<Checkpoint> save, Action<string> log)
{
    /// <summary>用複製的，一次搬幾封。</summary>
    public const int BatchSize = 50;

    /// <summary>用移動的指令，一次最多幾封。和主程式一次交出來的上限一樣，所以一個資料夾一個指令就搬完。</summary>
    public const int MoveBatchSize = 1000;

    /// <summary>一封最多試幾次。某一封一直讓主機斷線的話，不能每一輪都卡在這裡，從此收不到新通知。</summary>
    public const int MaxTries = 5;

    private Checkpoint _state = null!;

    public FolderRules Folders { get; init; } = FolderRules.Default;

    /// <summary>第一個指令（列資料夾）成功時呼叫。插件靠它判斷沿用的連線是不是一開始就斷了。</summary>
    public Action? OnListed { get; init; }

    /// <summary>記下使用者要這幾則的信在哪裡，還不動手。沒有搬過的信要移回來，就什麼都不用做。</summary>
    public static Checkpoint Want(Checkpoint checkpoint, IReadOnlyList<TrashChange> changes)
    {
        var moves = checkpoint.Moves.ToList();
        var unread = checkpoint.Unread.ToList();
        foreach (var change in changes)
        {
            if (TrackedMail.TryParse(change.ItemId) is not { } mail) continue;

            var move = moves.Find(m => m.Mail == mail) ?? (change.IsTrashed ? new MailMove(mail, mail, true) : null);
            if (move is null) continue;

            // 要搬走的信不再追蹤。繼續追蹤的話，下一輪在原本的資料夾找不到，會當成來源刪掉了，把回收桶裡的通知永久刪除
            var wasUnread = move.WasUnread || unread.Contains(mail);
            if (change.IsTrashed) unread.Remove(mail);

            // 換了方向，上一次的「複製之前」就沒有用了。放到最後面，超過上限時才不會先被丟掉
            var isSameWay = move.WantsTrash == change.IsTrashed;
            moves.Remove(move);
            moves.Add(move with { WantsTrash = change.IsTrashed, WasUnread = wasUnread, Tries = 0, Since = isSameWay ? move.Since : null });
        }

        return checkpoint with { Moves = moves, Unread = unread };
    }

    /// <summary>不搬了，信現在在哪裡就留在哪裡。使用者關掉開關之後用。搬過的還是記得在哪裡，之後打開開關才移得回來。</summary>
    public static Checkpoint Forget(Checkpoint checkpoint) => checkpoint with
    {
        Moves = [.. checkpoint.Moves.Select(m => m.IsDone ? m : Stay(m)).Where(m => m.At != m.Mail)],
        Cleared = null,
    };

    /// <summary>把還沒搬完的搬完。</summary>
    /// <returns>新的 checkpoint。</returns>
    /// <exception cref="Exception">斷線或逾時，已經做好的都存檔了，換一條連線再呼叫一次就會接著做。</exception>
    public async Task<Checkpoint> ResumeAsync(Checkpoint checkpoint, CancellationToken ct)
    {
        _state = checkpoint;
        if (!_state.HasUnfinishedMoves) return Finish();

        // 沿用的連線可能早就斷了。先做一件不會改信箱的事，這種斷線才不會算成試過一次
        var folders = await server.ListFoldersAsync(ct);
        OnListed?.Invoke();
        CountTry();
        await PutMarksBackAsync(ct);
        await ResolveAttemptsAsync(ct);
        await DeleteLeftoversAsync(ct);

        var way = server.MoveWay;
        if (way == MoveWay.None && Pending().ToList() is { Count: > 0 } stuck)
        {
            log($"主機沒有移動的指令，{stuck.Count} 封信沒有搬");
            GiveUp(stuck);
        }

        var trash = FolderSelection.Trash(folders, Folders)?.FullName;
        if (trash is null && Pending().Where(m => m.WantsTrash).ToList() is { Count: > 0 } lost)
        {
            log($"找不到資源回收筒，{lost.Count} 封信沒有搬");
            GiveUp(lost);
        }

        // 本來就在資源回收筒的不用搬。主機沒有標出來時，舊版的插件會對裡面的信跳通知
        GiveUp([.. Pending().Where(m => m.WantsTrash && m.At.Folder == trash)]);

        foreach (var group in Pending().GroupBy(m => (m.At.Folder, m.At.UidValidity, To: m.WantsTrash ? trash! : m.Mail.Folder)).ToList())
        {
            if (way == MoveWay.Move)
            {
                foreach (var batch in group.Chunk(MoveBatchSize)) await MoveAtOnceAsync(group.Key.Folder, group.Key.UidValidity, group.Key.To, batch, ct);
            }
            else
            {
                foreach (var batch in group.Chunk(BatchSize)) await MoveAsync(group.Key.Folder, group.Key.UidValidity, group.Key.To, batch, ct);
            }
        }

        return Finish();
    }

    private IEnumerable<MailMove> Pending() => _state.Moves.Where(m => !m.IsDone);

    // 已經回到原位、還沒看過的接著追蹤。沒有動過的不用記
    private Checkpoint Finish()
    {
        var home = _state.Moves.Where(m => m is { IsDone: true, IsInTrash: false, WasUnread: true }).ToList();
        _state = _state with
        {
            Unread = [.. _state.Unread, .. home.Select(m => m.Mail).Where(m => !_state.Unread.Contains(m))],
            Moves = [.. _state.Moves.Select(m => home.Contains(m) ? m with { WasUnread = false } : m).Where(m => !m.IsDone || m.At != m.Mail)],
        };
        return _state;
    }

    private void CountTry()
    {
        var tired = Pending().Where(m => m.Tries >= MaxTries).ToList();
        if (tired.Count > 0)
        {
            log($"試了 {MaxTries} 次還不行，{tired.Count} 封信不搬了");
            GiveUp(tired);
        }

        if (_state.Cleared is { Tries: >= MaxTries } cleared)
        {
            log($"{cleared.Folder}：{cleared.Uids.Count} 封信的刪除記號放不回去");
            _state = _state with { Cleared = null };
        }

        _state = _state with
        {
            Moves = [.. _state.Moves.Select(m => m.IsDone ? m : m with { Tries = m.Tries + 1 })],
            Cleared = _state.Cleared is { } left ? left with { Tries = left.Tries + 1 } : null,
        };
        save(_state);
    }

    private async Task PutMarksBackAsync(CancellationToken ct)
    {
        if (_state.Cleared is not { } cleared) return;
        await server.MarkDeletedAsync(cleared.Folder, cleared.UidValidity, cleared.Uids, ct);
        _state = _state with { Cleared = null };
        save(_state);
    }

    // 下了指令卻沒收到結果的，看信是不是其實已經搬過去了
    private async Task ResolveAttemptsAsync(CancellationToken ct)
    {
        foreach (var group in _state.Moves.Where(m => m.Attempt is not null).GroupBy(m => (m.At.Folder, m.At.UidValidity, m.Attempt!.To, ToValidity: m.Attempt.Since.UidValidity)).ToList())
        {
            // 還在原本的地方就是沒搬。要先看這個：別人可以寄一封 Message-ID 一樣的信，只看目的地會認錯
            var stillThere = await server.IdentifyAsync(group.Key.Folder, group.Key.UidValidity, UidsOf(group), ct);
            var lost = group.Where(m => stillThere?.ContainsKey(m.At.Uid) != true).ToList();
            var arrived = lost.Count == 0 ? [] : (await server.IdentifySinceAsync(group.Key.To, lost.MinBy(m => m.Attempt!.Since.UidNext)!.Attempt!.Since, ct) ?? new Dictionary<uint, string?>()).OrderBy(p => p.Key).ToList();

            var resolved = group.Except(lost).ToDictionary(m => m, m => m with { Attempt = null });
            foreach (var move in lost)
            {
                var index = move.Attempt!.MessageId is { } id ? arrived.FindIndex(p => p.Value == id) : -1;
                resolved[move] = move with { Attempt = null, At = index < 0 ? move.At : new TrackedMail(group.Key.To, group.Key.ToValidity, arrived[index].Key) };
                if (index >= 0) arrived.RemoveAt(index);
            }

            Replace(resolved);
            save(_state);
        }
    }

    private async Task MoveAtOnceAsync(string from, uint uidValidity, string to, IReadOnlyList<MailMove> moves, CancellationToken ct)
    {
        FolderPosition position;
        try
        {
            position = await server.GetPositionAsync(to, ct);
        }
        catch (FolderUnavailableException)
        {
            log($"{from}：主機不給搬到「{to}」，{moves.Count} 封信沒有搬");
            GiveUp(moves);
            return;
        }

        // 先記下來再下指令，沒收到結果時才知道要去哪裡找
        var hasAsked = false;
        var moved = await server.MoveAsync(from, uidValidity, UidsOf(moves), to, here =>
        {
            hasAsked = true;
            var going = moves.Where(m => here.ContainsKey(m.At.Uid)).ToDictionary(m => m, m => m with { Attempt = new MoveAttempt(to, position, here[m.At.Uid]) });
            Without(moves, m => !going.ContainsKey(m), n => $"{from}：{n} 封信已經不在了，沒有搬");
            moves = [.. going.Values];
            Replace(going);
            save(_state);
        }, ct);

        if (!hasAsked)
        {
            log($"{from}：資料夾重建過或打不開，{moves.Count} 封信沒有搬");
            GiveUp(moves);
            return;
        }

        Replace(moves.Where(m => moved?.ContainsKey(m.At.Uid) == true).ToDictionary(m => m, m => m with { At = new TrackedMail(to, position.UidValidity, moved![m.At.Uid]), Attempt = null }));
        save(_state);

        // 主機沒有說新的編號，或只搬了一部分
        await ResolveAttemptsAsync(ct);
        if (moved is not null) return;

        var mails = moves.Select(m => m.Mail).ToHashSet();
        if (Pending().Where(m => mails.Contains(m.Mail)).ToList() is not { Count: > 0 } refused) return;
        log($"{from}：主機不給搬到「{to}」，{refused.Count} 封信沒有搬");
        GiveUp(refused);
    }

    private async Task MoveAsync(string from, uint uidValidity, string to, IReadOnlyList<MailMove> moves, CancellationToken ct)
    {
        var ids = await server.IdentifyAsync(from, uidValidity, UidsOf(moves), ct);
        if (ids is null)
        {
            log($"{from}：資料夾重建過或打不開，{moves.Count} 封信沒有搬");
            GiveUp(moves);
            return;
        }

        moves = Without(moves, m => !ids.ContainsKey(m.At.Uid), n => $"{from}：{n} 封信已經不在了，沒有搬");
        moves = Without(moves, m => ids[m.At.Uid] is null, n => $"{from}：{n} 封信沒有 Message-ID，認不出來，沒有搬");
        if (moves.Count == 0) return;

        FolderPosition position;
        try
        {
            position = await server.GetPositionAsync(to, ct);
        }
        catch (FolderUnavailableException)
        {
            Refused();
            return;
        }

        // 上一次複製到一半斷線的，可能其實已經複製好了，先找找看，才不會多一封
        var copies = new Dictionary<MailMove, uint>();
        if (moves.Select(m => m.Since).OfType<FolderPosition>().Where(s => s.UidValidity == position.UidValidity).MinBy(s => s.UidNext) is { } since)
            await FindCopiesAsync(since, [.. moves.Where(m => m.Since is not null)]);

        var left = moves.Where(m => !copies.ContainsKey(m)).ToList();
        if (left.Count > 0)
        {
            // 重試的留著第一次的位置，上一次複製的如果晚一點才出現也找得到
            var marked = left.ToDictionary(m => m, m => m with { Since = m.Since?.UidValidity == position.UidValidity ? m.Since : position });
            Replace(marked);
            moves = [.. moves.Select(m => marked.GetValueOrDefault(m, m))];
            left = [.. marked.Values];
            save(_state);

            if (!await server.CopyAsync(from, uidValidity, UidsOf(left), to, ct))
            {
                moves = left;
                Refused();
                return;
            }

            await FindCopiesAsync(position, left);
        }

        // 主機說複製好了也不能相信，在目的地找到同一封的才能刪原本的
        moves = Without(moves, m => !copies.ContainsKey(m), n => $"{from}：{n} 封信複製到「{to}」之後找不到，沒有搬");
        Replace(moves.ToDictionary(m => m, m => m with { At = new TrackedMail(to, position.UidValidity, copies[m]), Leftover = m.At, Since = null }));
        save(_state);
        await DeleteLeftoversAsync(ct);

        async Task FindCopiesAsync(FolderPosition after, IReadOnlyList<MailMove> wanted)
        {
            var found = (await server.IdentifySinceAsync(to, after, ct) ?? new Dictionary<uint, string?>()).OrderBy(p => p.Key).ToList();
            foreach (var move in wanted.OrderBy(m => m.At.Uid))
            {
                var copy = found.FindIndex(p => p.Value == ids[move.At.Uid]);
                if (copy < 0) continue;
                copies[move] = found[copy].Key;
                found.RemoveAt(copy);
            }
        }

        void Refused()
        {
            log($"{from}：主機不給搬到「{to}」，{moves.Count} 封信沒有搬");
            GiveUp(moves);
        }
    }

    // 刪之前再看一次另一份還在不在。接著上次做的話，中間使用者可能在網頁清空了資源回收筒
    private async Task DeleteLeftoversAsync(CancellationToken ct)
    {
        foreach (var group in _state.Moves.Where(m => m.Leftover is not null).GroupBy(m => (m.At.Folder, m.At.UidValidity, From: m.Leftover!.Folder, FromValidity: m.Leftover.UidValidity)).ToList())
        {
            foreach (var batch in group.Chunk(BatchSize))
            {
                var copies = await server.IdentifyAsync(group.Key.Folder, group.Key.UidValidity, UidsOf(batch), ct);
                var safe = batch.Where(m => copies?.ContainsKey(m.At.Uid) == true).ToList();
                var alone = batch.Except(safe).ToList();
                if (alone.Count > 0)
                {
                    // 原本那封是最後一份，留著，當成沒有搬
                    log($"{group.Key.Folder}：剛搬過去的 {alone.Count} 封信不見了，原本的留著");
                    Replace(alone.ToDictionary(m => m, m => m with { At = m.Leftover!, Leftover = null, WantsTrash = m.Leftover!.Folder != m.Mail.Folder }));
                }

                if (safe.Count > 0)
                {
                    if (!await server.DeleteAsync(group.Key.From, group.Key.FromValidity, [.. safe.Select(m => m.Leftover!.Uid)], RememberMarks, ct))
                    {
                        log($"{group.Key.From}：原本的 {safe.Count} 封信刪不掉，兩邊都有");
                        await PutMarksBackAsync(ct);
                    }

                    Replace(safe.ToDictionary(m => m, m => m with { Leftover = null }));
                    _state = _state with { Cleared = null };
                }

                save(_state);

                void RememberMarks(IReadOnlyList<uint> uids)
                {
                    _state = _state with { Cleared = new ClearedMarks(group.Key.From, group.Key.FromValidity, uids) };
                    save(_state);
                }
            }
        }
    }

    // 放棄的那幾封，現在在哪裡就算在哪裡
    private void GiveUp(IReadOnlyCollection<MailMove> moves)
    {
        if (moves.Count == 0) return;
        Replace(moves.ToDictionary(m => m, Stay));
        save(_state);
    }

    private static MailMove Stay(MailMove move) => move with { WantsTrash = move.IsInTrash, Leftover = null, Since = null, Attempt = null };

    private List<MailMove> Without(IReadOnlyList<MailMove> moves, Func<MailMove, bool> isBad, Func<int, string> why)
    {
        var bad = moves.Where(isBad).ToList();
        if (bad.Count == 0) return [.. moves];
        log(why(bad.Count));
        GiveUp(bad);
        return [.. moves.Except(bad)];
    }

    private void Replace(IReadOnlyDictionary<MailMove, MailMove> changed) =>
        _state = _state with { Moves = [.. _state.Moves.Select(m => changed.GetValueOrDefault(m, m))] };

    private static List<uint> UidsOf(IEnumerable<MailMove> moves) => [.. moves.Select(m => m.At.Uid)];
}
