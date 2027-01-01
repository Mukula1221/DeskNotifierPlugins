using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.Plugins.Mail.SignIn;

namespace DeskNotifier.Plugins.Mail.Tests;

/// <summary>
/// 記憶體裡的信箱，所有連線共用。資料夾名稱用「/」分層，例如「專案/客戶A」。
/// Calls 依順序記下每條連線的每次呼叫，寫法是「連線編號 方法 參數」，例如「1 GetPosition INBOX」。
/// </summary>
internal sealed class FakeMailbox
{
    private readonly object _gate = new();
    private readonly List<FakeFolder> _folders = [];
    private readonly List<string> _calls = [];
    private readonly List<FakeMailServer> _connections = [];
    private readonly Dictionary<(string Folder, uint Uid), FakeBody> _bodies = [];

    private sealed class FakeFolder(string fullName, FolderRole role, bool canOpen, uint validity)
    {
        public string FullName { get; } = fullName;
        public FolderRole Role { get; } = role;
        public bool CanOpen { get; } = canOpen;
        public uint Validity { get; set; } = validity;
        public uint UidNext { get; set; } = 1;
        public bool IsBroken { get; set; }
        public bool HidesStates { get; set; }
        public List<MailSummary> Mails { get; } = [];
    }

    /// <summary>每次 ListFolders 之前呼叫，可以在這裡放新信。</summary>
    public Action? BeforeList { get; set; }

    /// <summary>每條新連線建立時呼叫，可以在這裡讓那條連線的某個方法丟例外。</summary>
    public Action<FakeMailServer>? OnConnect { get; set; }

    /// <summary>true 時每個方法都等到取消為止，模擬不回應的主機。</summary>
    public bool Hangs { get; set; }

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    public IReadOnlyList<FakeMailServer> Connections
    {
        get
        {
            lock (_gate) return [.. _connections];
        }
    }

    public int SignIns => Calls.Count(c => c.Split(' ')[1] == "SignIn");

    public FakeMailServer Connect()
    {
        FakeMailServer server;
        lock (_gate)
        {
            server = new FakeMailServer(this, _connections.Count + 1);
            _connections.Add(server);
        }

        OnConnect?.Invoke(server);
        return server;
    }

    public FakeMailbox AddFolder(string fullName, FolderRole role = FolderRole.Normal, bool canOpen = true, uint validity = 1)
    {
        lock (_gate) _folders.Add(new FakeFolder(fullName, role, canOpen, validity));
        return this;
    }

    public void RemoveFolder(string fullName)
    {
        lock (_gate) _folders.RemoveAll(f => f.FullName == fullName);
    }

    /// <summary>資料夾還在清單上，但是打不開：問位置、讀新信丟 FolderUnavailableException，問狀態回傳 null。</summary>
    public void Break(string fullName, bool isBroken = true)
    {
        lock (_gate) Find(fullName)!.IsBroken = isBroken;
    }

    /// <summary>問位置、讀新信照常，只有問狀態時回傳 null，模擬兩個指令之間資料夾變成打不開。</summary>
    public void HideStates(string fullName, bool hides = true)
    {
        lock (_gate) Find(fullName)!.HidesStates = hides;
    }

    public void SetValidity(string fullName, uint validity)
    {
        lock (_gate) Find(fullName)!.Validity = validity;
    }

    /// <summary>放一封新信，回傳它的 UID。</summary>
    public uint Deliver(
        string folder, DateTimeOffset received, string? subject = "測試環境好了", string? fromName = "王小明",
        string? fromAddress = "wang@example.com", string? messageId = null, DateTimeOffset? sent = null, bool isSeen = false, ulong? gmailId = null)
    {
        lock (_gate)
        {
            var target = Find(folder)!;
            var uid = target.UidNext++;
            target.Mails.Add(new MailSummary(
                uid, messageId ?? $"{uid}.{folder}@example.com", fromName, fromAddress, subject, sent, received, isSeen, false) { GmailId = gmailId });
            return uid;
        }
    }

    private readonly Dictionary<(string Folder, uint Uid), string[]> _tabs = [];

    /// <summary>主機不讓插件問信在哪個分頁。</summary>
    public bool RefusesTabs { get; set; }

    /// <summary>這封信在 Gmail 的哪幾個分頁，例如 promotions。</summary>
    public void SetTabs(string folder, uint uid, params string[] tabs)
    {
        lock (_gate) _tabs[(folder, uid)] = tabs;
    }

    internal IReadOnlySet<uint>? FindInTabs(string folder, IReadOnlyCollection<uint> uids, IReadOnlyList<string> tabs)
    {
        lock (_gate) return RefusesTabs ? null : uids.Where(uid => _tabs.GetValueOrDefault((folder, uid), []).Any(tabs.Contains)).ToHashSet();
    }

    public bool IsSeen(string folder, uint uid)
    {
        lock (_gate) return Find(folder)!.Mails.Single(m => m.Uid == uid).IsSeen;
    }

    // 和 IMAP 一樣：資料夾不在、打不開，或重建過（UIDVALIDITY 不一樣）就不改
    public bool SetSeen(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, bool isSeen)
    {
        lock (_gate)
        {
            if (Find(folder) is not { CanOpen: true, IsBroken: false } target || target.Validity != uidValidity) return false;
            for (var i = 0; i < target.Mails.Count; i++)
            {
                if (uids.Contains(target.Mails[i].Uid)) target.Mails[i] = target.Mails[i] with { IsSeen = isSeen };
            }

            return true;
        }
    }

    /// <summary>這個資料夾裡還在的信，用 Message-ID 看，標成刪除的不算。</summary>
    public IReadOnlyList<string> MailsIn(string folder)
    {
        lock (_gate) return [.. Find(folder)!.Mails.Where(m => !m.IsDeleted).Select(m => m.MessageId!)];
    }

    public MoveWay MoveWay { get; set; } = MoveWay.Copy;

    /// <summary>主機不給移動。</summary>
    public bool RefusesToMove { get; set; }

    /// <summary>主機沒有說新的編號。</summary>
    public bool HidesNewNumbers { get; set; }

    /// <summary>一個指令最多只搬這幾封，還是說成功。</summary>
    public int MovesAtMost { get; set; } = int.MaxValue;

    internal IReadOnlyDictionary<uint, uint>? Move(string folder, IReadOnlyCollection<uint> uids, string target)
    {
        lock (_gate)
        {
            if (RefusesToMove || Find(target) is not { CanOpen: true, IsBroken: false } to) return null;
            var from = Find(folder)!;
            var moved = new Dictionary<uint, uint>();
            foreach (var mail in from.Mails.Where(m => uids.Contains(m.Uid)).OrderBy(m => m.Uid).Take(MovesAtMost).ToList())
            {
                moved[mail.Uid] = to.UidNext;
                to.Mails.Add(mail with { Uid = to.UidNext++ });
                from.Mails.Remove(mail);
            }

            return HidesNewNumbers ? new Dictionary<uint, uint>() : moved;
        }
    }

    /// <summary>主機說複製好了，其實什麼都沒做。</summary>
    public bool PretendsToCopy { get; set; }

    internal IReadOnlyDictionary<uint, string?>? Identify(string folder, uint uidValidity, Func<uint, bool> isWanted)
    {
        lock (_gate)
        {
            if (Find(folder) is not { CanOpen: true, IsBroken: false } target || target.Validity != uidValidity) return null;
            return target.Mails.Where(m => !m.IsDeleted && isWanted(m.Uid)).ToDictionary(m => m.Uid, m => MailRules.HashMessageId(m.MessageId));
        }
    }

    internal bool Copy(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target)
    {
        lock (_gate)
        {
            if (Find(folder) is not { CanOpen: true, IsBroken: false } from || from.Validity != uidValidity || Find(target) is not { CanOpen: true, IsBroken: false } to) return false;
            if (PretendsToCopy) return true;
            foreach (var mail in from.Mails.Where(m => uids.Contains(m.Uid)).OrderBy(m => m.Uid).ToList()) to.Mails.Add(mail with { Uid = to.UidNext++ });
            return true;
        }
    }

    // 和沒有 UIDPLUS 的主機一樣：別的信的刪除記號先拿掉，清完再放回去
    internal bool Delete(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, Action<IReadOnlyList<uint>> beforeClearing)
    {
        lock (_gate)
        {
            if (Find(folder) is not { CanOpen: true, IsBroken: false } target || target.Validity != uidValidity) return false;
            var others = target.Mails.Where(m => m.IsDeleted && !uids.Contains(m.Uid)).Select(m => m.Uid).ToList();
            if (others.Count > 0) beforeClearing(others);
            target.Mails.RemoveAll(m => uids.Contains(m.Uid));
            return true;
        }
    }

    public void SetFlags(string folder, uint uid, bool isSeen = false, bool isDeleted = false)
    {
        lock (_gate)
        {
            var mails = Find(folder)!.Mails;
            var index = mails.FindIndex(m => m.Uid == uid);
            mails[index] = mails[index] with { IsSeen = isSeen, IsDeleted = isDeleted };
        }
    }

    public void RemoveMail(string folder, uint uid)
    {
        lock (_gate) Find(folder)!.Mails.RemoveAll(m => m.Uid == uid);
    }

    internal void Record(int connection, string call)
    {
        lock (_gate) _calls.Add($"{connection} {call}");
    }

    internal IReadOnlyList<MailFolder> ListFolders()
    {
        BeforeList?.Invoke();
        lock (_gate)
        {
            return
            [
                .. _folders.Select(f =>
                {
                    var slash = f.FullName.LastIndexOf('/');
                    return new MailFolder(
                        f.FullName, slash < 0 ? f.FullName : f.FullName[(slash + 1)..], slash < 0 ? null : f.FullName[..slash], f.Role, f.CanOpen);
                }),
            ];
        }
    }

    internal FolderPosition GetPosition(string folder)
    {
        lock (_gate)
        {
            var target = Openable(folder);
            return new FolderPosition(target.Validity, target.UidNext);
        }
    }

    internal IReadOnlyList<MailSummary> FetchNew(string folder, uint fromUid, int limit)
    {
        lock (_gate) return [.. Openable(folder).Mails.Where(m => m.Uid >= fromUid).OrderBy(m => m.Uid).TakeLast(limit)];
    }

    /// <summary>放一封信的內文。沒放的信是只有一行「內文」的純文字。</summary>
    public void SetBody(string folder, uint uid, string? text, bool isHtml = false, IReadOnlyList<MailAttachment>? attachments = null, bool isUnreadable = false)
    {
        lock (_gate) _bodies[(folder, uid)] = new FakeBody(text, isHtml, attachments ?? [], isUnreadable);
    }

    internal IReadOnlyDictionary<uint, MailStructure>? GetStructures(string folder, IReadOnlyCollection<uint> uids)
    {
        lock (_gate)
        {
            if (Find(folder) is not { IsBroken: false } target) return null;
            return target.Mails.Where(m => uids.Contains(m.Uid)).ToDictionary(m => m.Uid, m =>
            {
                var body = BodyOf(folder, m.Uid);
                var part = body.Text is null ? null : new MailTextPart("1", body.IsHtml, "utf-8", null, System.Text.Encoding.UTF8.GetByteCount(body.Text));
                return new MailStructure(part, body.Attachments);
            });
        }
    }

    internal bool Has(TrackedMail mail)
    {
        lock (_gate) return Find(mail.Folder) is { IsBroken: false } folder && folder.Validity == mail.UidValidity && folder.Mails.Any(m => m.Uid == mail.Uid);
    }

    internal IReadOnlyList<TrackedMail> FindMails(string folder, string messageId)
    {
        lock (_gate) return Find(folder) is { IsBroken: false } target ? [.. target.Mails.Where(m => m.MessageId == messageId).Reverse().Select(m => new TrackedMail(folder, target.Validity, m.Uid))] : [];
    }

    internal FetchedText? FetchText(string folder, uint uid, int maxBytes)
    {
        lock (_gate)
        {
            var body = BodyOf(folder, uid);
            if (body.IsUnreadable || body.Text is null) return null;
            var bytes = System.Text.Encoding.UTF8.GetBytes(body.Text);
            var length = Math.Min(bytes.Length, maxBytes);
            return new FetchedText(System.Text.Encoding.UTF8.GetString(bytes, 0, length), length);
        }
    }

    private FakeBody BodyOf(string folder, uint uid) => _bodies.TryGetValue((folder, uid), out var body) ? body : new FakeBody("內文", false, [], false);

    private sealed record FakeBody(string? Text, bool IsHtml, IReadOnlyList<MailAttachment> Attachments, bool IsUnreadable);

    internal FolderStates? GetStates(string folder, IReadOnlyCollection<uint> uids)
    {
        lock (_gate)
        {
            if (Find(folder) is not { IsBroken: false, HidesStates: false } target) return null;
            var states = target.Mails.Where(m => uids.Contains(m.Uid)).ToDictionary(m => m.Uid, m => new MailState(m.IsSeen, m.IsDeleted));
            return new FolderStates(target.Validity, states);
        }
    }

    private FakeFolder? Find(string fullName) => _folders.FirstOrDefault(f => f.FullName == fullName);

    private FakeFolder Openable(string folder) =>
        Find(folder) is { IsBroken: false } target
            ? target
            : throw new FolderUnavailableException(folder, new InvalidOperationException("主機說沒有這個資料夾"));
}

/// <summary>一條連到 <see cref="FakeMailbox"/> 的連線。Dispose 之後再呼叫會丟 ObjectDisposedException，和 MailKit 一樣。</summary>
internal sealed class FakeMailServer(FakeMailbox mailbox, int number) : IMailServer
{
    private readonly Dictionary<string, Exception> _failures = [];
    private readonly HashSet<string> _dropsAfter = [];
    private readonly HashSet<string> _dropsBefore = [];
    private bool _isDropped;

    public int Number { get; } = number;

    public bool IsDisposed { get; private set; }

    public (string Host, string Account, string Password)? SignedInWith { get; private set; }

    /// <summary>之後每次呼叫 <paramref name="method"/>（例如 "ListFolders"、"SignIn"）都丟 <paramref name="error"/>。</summary>
    public void Fail(string method, Exception error)
    {
        lock (_failures) _failures[method] = error;
    }

    public async Task SignInAsync(string host, string account, MailCredential credential, CancellationToken ct)
    {
        SignedInWith = (host, account, (credential as PasswordCredential)?.Password ?? "");
        await EnterAsync("SignIn", host, ct);
    }

    public async Task<IReadOnlyList<MailFolder>> ListFoldersAsync(CancellationToken ct)
    {
        await EnterAsync("ListFolders", null, ct);
        return mailbox.ListFolders();
    }

    public async Task<FolderPosition> GetPositionAsync(string folder, CancellationToken ct)
    {
        await EnterAsync("GetPosition", folder, ct);
        return mailbox.GetPosition(folder);
    }

    public async Task<IReadOnlyList<MailSummary>> FetchNewAsync(string folder, uint fromUid, int limit, CancellationToken ct)
    {
        await EnterAsync("FetchNew", $"{folder} {fromUid} {limit}", ct);
        return mailbox.FetchNew(folder, fromUid, limit);
    }

    public async Task<IReadOnlySet<uint>?> FindInTabsAsync(string folder, IReadOnlyCollection<uint> uids, IReadOnlyList<string> tabs, CancellationToken ct)
    {
        await EnterAsync("FindInTabs", $"{folder} {string.Join(",", uids)} {string.Join(",", tabs)}", ct);
        return mailbox.FindInTabs(folder, uids, tabs);
    }

    public async Task<FolderStates?> GetStatesAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        await EnterAsync("GetStates", $"{folder} {string.Join(",", uids)}", ct);
        return mailbox.GetStates(folder, uids);
    }

    public async Task<IReadOnlyDictionary<uint, MailStructure>?> GetStructuresAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        await EnterAsync("GetStructures", $"{folder} {string.Join(",", uids)}", ct);
        return mailbox.GetStructures(folder, uids);
    }

    public async Task<FetchedText?> FetchTextAsync(string folder, uint uid, MailTextPart part, int maxBytes, CancellationToken ct)
    {
        await EnterAsync("FetchText", $"{folder} {uid} {maxBytes}", ct);
        return mailbox.FetchText(folder, uid, maxBytes);
    }

    public async Task<bool> SaveAttachmentAsync(TrackedMail mail, string section, string? transferEncoding, Stream destination, CancellationToken ct)
    {
        await EnterAsync("SaveAttachment", $"{mail.Folder} {mail.UidValidity} {mail.Uid} {section} {transferEncoding}", ct);
        if (!mailbox.Has(mail)) return false;
        await destination.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{mail.Folder} {mail.Uid} {section}"), ct);
        return true;
    }

    public async Task<IReadOnlyList<TrackedMail>> FindAsync(string folder, string messageId, CancellationToken ct)
    {
        await EnterAsync("Find", $"{folder} {messageId}", ct);
        return mailbox.FindMails(folder, messageId);
    }

    public async Task<bool> SetSeenAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, bool seen, CancellationToken ct)
    {
        await EnterAsync("SetSeen", $"{folder} {uidValidity} {string.Join(",", uids)} {seen}", ct);
        return mailbox.SetSeen(folder, uidValidity, uids, seen);
    }

    public async Task<IReadOnlyDictionary<uint, string?>?> IdentifyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        await EnterAsync("Identify", $"{folder} {string.Join(",", uids)}", ct);
        return Leave("Identify", mailbox.Identify(folder, uidValidity, uids.Contains));
    }

    public async Task<IReadOnlyDictionary<uint, string?>?> IdentifySinceAsync(string folder, FolderPosition since, CancellationToken ct)
    {
        await EnterAsync("IdentifySince", $"{folder} {since.UidNext}", ct);
        return Leave("IdentifySince", mailbox.Identify(folder, since.UidValidity, uid => uid >= since.UidNext));
    }

    public MoveWay MoveWay => mailbox.MoveWay;

    public async Task<IReadOnlyDictionary<uint, uint>?> MoveAsync(
        string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, Action<IReadOnlyDictionary<uint, string?>> beforeMoving, CancellationToken ct)
    {
        await EnterAsync("Move", $"{folder} {uids.Count} {target}", ct);
        if (mailbox.Identify(folder, uidValidity, uids.Contains) is not { } here) return null;
        beforeMoving(here);
        if (here.Count == 0) return new Dictionary<uint, uint>();
        await EnterAsync("MoveCommand", null, ct);
        return Leave("Move", mailbox.Move(folder, [.. here.Keys], target));
    }

    public async Task<bool> CopyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, CancellationToken ct)
    {
        await EnterAsync("Copy", $"{folder} {string.Join(",", uids)} {target}", ct);
        return Leave("Copy", mailbox.Copy(folder, uidValidity, uids, target));
    }

    public async Task<bool> DeleteAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, Action<IReadOnlyList<uint>> beforeClearing, CancellationToken ct)
    {
        await EnterAsync("Delete", $"{folder} {string.Join(",", uids)}", ct);
        return Leave("Delete", mailbox.Delete(folder, uidValidity, uids, beforeClearing));
    }

    public async Task MarkDeletedAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        await EnterAsync("MarkDeleted", $"{folder} {string.Join(",", uids)}", ct);
        foreach (var uid in uids) mailbox.SetFlags(folder, uid, isDeleted: true);
    }

    /// <summary>之後第一次呼叫 <paramref name="method"/> 時，主機做完才斷線，呼叫的人收不到結果。這條連線之後都不能用。</summary>
    public void DropAfter(string method)
    {
        lock (_failures) _dropsAfter.Add(method);
    }

    /// <summary>之後第一次呼叫 <paramref name="method"/> 時斷線，主機沒有收到。這條連線之後都不能用。</summary>
    public void DropBefore(string method)
    {
        lock (_failures) _dropsBefore.Add(method);
    }

    private T Leave<T>(string method, T result)
    {
        lock (_failures)
        {
            if (!_dropsAfter.Contains(method)) return result;
            _isDropped = true;
        }

        throw new IOException("斷線了");
    }

    public Task SignOutAsync(CancellationToken ct)
    {
        mailbox.Record(Number, "SignOut");
        IsDisposed = true;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        mailbox.Record(Number, "Dispose");
        IsDisposed = true;
    }

    private async Task EnterAsync(string method, string? argument, CancellationToken ct)
    {
        mailbox.Record(Number, argument is null ? method : $"{method} {argument}");
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (mailbox.Hangs) await Task.Delay(Timeout.Infinite, ct);
        ct.ThrowIfCancellationRequested();

        Exception? error;
        lock (_failures)
        {
            if (_dropsBefore.Contains(method)) _isDropped = true;
            if (_isDropped) throw new IOException("斷線了");
            _failures.TryGetValue(method, out error);
        }

        if (error is not null) throw error;
    }
}
