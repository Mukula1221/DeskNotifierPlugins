using System.Globalization;
using System.Text.Json;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;

namespace DeskNotifier.Plugins.Mail;

/// <summary>下了移動的指令，還沒收到結果。還留著代表中間斷線，不知道搬了沒有。</summary>
/// <param name="To">要搬到哪個資料夾。</param>
/// <param name="Since">下指令之前那個資料夾的位置，搬過去的信編號在這之後。</param>
/// <param name="MessageId">Message-ID 的雜湊，到那個資料夾找信時用。信沒有的話是 null，就找不到。</param>
internal sealed record MoveAttempt(string To, FolderPosition Since, string? MessageId);

/// <summary>一封使用者刪除或復原過的信，現在在哪裡、要去哪裡。</summary>
/// <param name="Mail">通知的識別碼，搬到哪裡都不變。</param>
/// <param name="At">現在在哪個資料夾、編號多少。每搬一次編號都會換。</param>
/// <param name="WantsTrash">使用者要它在資源回收筒，false 是原本的資料夾。</param>
internal sealed record MailMove(TrackedMail Mail, TrackedMail At, bool WantsTrash)
{
    /// <summary>已經複製到 <see cref="At"/>，原本這一封還沒刪。</summary>
    public TrackedMail? Leftover { get; init; }

    /// <summary>開始複製之前目的地的位置。複製到一半斷線的話，從這裡之後找有沒有其實已經複製好了。</summary>
    public FolderPosition? Since { get; init; }

    /// <summary>還沒收到結果的移動。使用者換了方向也不能丟，信可能已經在另一邊。</summary>
    public MoveAttempt? Attempt { get; init; }

    /// <summary>通知過、還沒讀。搬回來之後要接著追蹤。</summary>
    public bool WasUnread { get; init; }

    public int Tries { get; init; }

    public bool IsInTrash => At.Folder != Mail.Folder;

    public bool IsDone => Leftover is null && Attempt is null && WantsTrash == IsInTrash;
}

/// <summary>清掉信的時候，暫時拿掉刪除記號的別的信。還留著代表中間斷線，記號要放回去。</summary>
internal sealed record ClearedMarks(string Folder, uint UidValidity, IReadOnlyList<uint> Uids)
{
    public int Tries { get; init; }
}

/// <summary>
/// 存在主程式的「看到哪裡」。會存成沒有加密的檔案，所以只放資料夾位置、UID 和 Message-ID 的雜湊，不放主旨和寄件人。
/// </summary>
internal sealed record Checkpoint(
    DateTimeOffset LastPollAt,
    IReadOnlyDictionary<string, FolderPosition> Folders,
    IReadOnlyList<TrackedMail> Unread,
    IReadOnlyList<string> RecentMessageIdHashes)
{
    public const int MaxUnread = 100;
    public const int MaxRecent = 200;

    /// <summary>記住幾封搬過的信在哪裡。超過丟最舊的，那幾則復原時信不會跟著回來。還沒搬完的不丟。</summary>
    public const int MaxMoved = 300;

    private const int Version = 1;

    /// <summary>搬過和正要搬的信，最近的在後面。</summary>
    public IReadOnlyList<MailMove> Moves { get; init; } = [];

    /// <summary>要放回去的刪除記號，沒有的話是 null。</summary>
    public ClearedMarks? Cleared { get; init; }

    /// <summary>還有信沒搬完，或刪除記號沒放回去。</summary>
    public bool HasUnfinishedMoves => Cleared is not null || Moves.Any(m => !m.IsDone);

    /// <summary>這則通知的信現在在哪裡。沒有搬過就是原本的地方。</summary>
    public TrackedMail LocationOf(TrackedMail mail) => Moves.FirstOrDefault(m => m.Mail == mail)?.At ?? mail;

    /// <summary>null、空字串、看不懂、版本不對、欄位缺或型別錯都回傳 null，不丟例外。</summary>
    public static Checkpoint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetUInt(root, "v", out var version) || version != Version
                || Str(root, "last") is not { } lastText
                || !DateTimeOffset.TryParse(lastText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                || !root.TryGetProperty("folders", out var folderObject) || folderObject.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("unread", out var unreadArray) || unreadArray.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("recent", out var recentArray) || recentArray.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var folders = new Dictionary<string, FolderPosition>();
            foreach (var property in folderObject.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object
                    || !TryGetUInt(property.Value, "validity", out var validity)
                    || !TryGetUInt(property.Value, "next", out var next))
                {
                    return null;
                }

                folders[property.Name] = new FolderPosition(validity, next);
            }

            var unread = new List<TrackedMail>();
            foreach (var entry in unreadArray.EnumerateArray())
            {
                if (Mail(entry) is not { } mail) return null;
                unread.Add(mail);
            }

            var recent = new List<string>();
            foreach (var hash in recentArray.EnumerateArray())
            {
                if (hash.ValueKind != JsonValueKind.String) return null;
                recent.Add(hash.GetString()!);
            }

            // 1.3.0 才有，舊的沒有這兩個欄位
            var moves = new List<MailMove>();
            if (root.TryGetProperty("moves", out var moveArray))
            {
                foreach (var entry in moveArray.EnumerateArray())
                {
                    if (Move(entry) is not { } move) return null;
                    moves.Add(move);
                }
            }

            ClearedMarks? cleared = null;
            if (root.TryGetProperty("cleared", out var marks) && marks.ValueKind != JsonValueKind.Null)
            {
                if (Str(marks, "folder") is not { } folder || !TryGetUInt(marks, "validity", out var validity) || !TryGetUInt(marks, "tries", out var tries)) return null;
                cleared = new ClearedMarks(folder, validity, [.. marks.GetProperty("uids").EnumerateArray().Select(u => u.GetUInt32())]) { Tries = (int)tries };
            }

            return new Checkpoint(last, folders, unread, recent) { Moves = moves, Cleared = cleared };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // 字串裡有單獨的 surrogate 跳脫（例如 \ud800）時，JsonDocument.Parse 不會擋，GetString 和 Name 才丟 InvalidOperationException
            return null;
        }
    }

    /// <summary>Unread 和 RecentMessageIdHashes 超過上限時，只留清單最後面（最新）的。</summary>
    public string Serialize() => JsonSerializer.Serialize(new
    {
        v = Version,
        last = LastPollAt.ToString("O", CultureInfo.InvariantCulture),
        folders = Folders.ToDictionary(f => f.Key, f => new { validity = f.Value.UidValidity, next = f.Value.UidNext }),
        unread = TakeLast(Unread, MaxUnread).Select(Written),
        recent = TakeLast(RecentMessageIdHashes, MaxRecent),
        moves = KeptMoves().Select(m => new
        {
            mail = Written(m.Mail),
            at = Written(m.At),
            trash = m.WantsTrash,
            left = m.Leftover is { } left ? Written(left) : null,
            since = m.Since is { } since ? new { validity = since.UidValidity, next = since.UidNext } : null,
            attempt = m.Attempt is { } attempt ? new { to = attempt.To, validity = attempt.Since.UidValidity, next = attempt.Since.UidNext, id = attempt.MessageId } : null,
            unread = m.WasUnread,
            tries = m.Tries,
        }),
        cleared = Cleared is { } cleared ? new { folder = cleared.Folder, validity = cleared.UidValidity, uids = cleared.Uids, tries = cleared.Tries } : null,
    });

    private IEnumerable<MailMove> KeptMoves()
    {
        // 移回來還沒看的，忘了搬到哪裡就會在原本的編號找不到，被當成來源刪掉了
        var drop = Moves.Where(m => m.IsDone && !Unread.Contains(m.Mail)).Take(Moves.Count - MaxMoved).ToHashSet();
        return Moves.Where(m => !drop.Contains(m));
    }

    private static object Written(TrackedMail mail) => new { folder = mail.Folder, validity = mail.UidValidity, uid = mail.Uid };

    private static TrackedMail? Mail(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object && Str(entry, "folder") is { } folder && TryGetUInt(entry, "validity", out var validity) && TryGetUInt(entry, "uid", out var uid)
            ? new TrackedMail(folder, validity, uid)
            : null;

    // 缺欄位時 GetProperty 丟 KeyNotFoundException，型別不對丟 InvalidOperationException，Parse 會接住
    private static MailMove? Move(JsonElement entry)
    {
        if (Mail(entry.GetProperty("mail")) is not { } mail || Mail(entry.GetProperty("at")) is not { } at || !TryGetUInt(entry, "tries", out var tries)) return null;

        var (left, since) = (entry.GetProperty("left"), entry.GetProperty("since"));
        TrackedMail? leftover = null;
        if (left.ValueKind != JsonValueKind.Null && (leftover = Mail(left)) is null) return null;

        // 電子郵件插件出來之後才有，Mail2000 1.4.0 以前存的檔沒有
        MoveAttempt? attempt = null;
        if (entry.TryGetProperty("attempt", out var tried) && tried.ValueKind != JsonValueKind.Null)
        {
            if (Str(tried, "to") is not { } to || !TryGetUInt(tried, "validity", out var validity) || !TryGetUInt(tried, "next", out var next)) return null;
            attempt = new MoveAttempt(to, new FolderPosition(validity, next), Str(tried, "id"));
        }

        return new MailMove(mail, at, entry.GetProperty("trash").GetBoolean())
        {
            Leftover = leftover,
            Attempt = attempt,
            Since = since.ValueKind == JsonValueKind.Null ? null : new FolderPosition(since.GetProperty("validity").GetUInt32(), since.GetProperty("next").GetUInt32()),
            WasUnread = entry.GetProperty("unread").GetBoolean(),
            Tries = (int)tries,
        };
    }

    private static IEnumerable<T> TakeLast<T>(IReadOnlyList<T> list, int max) => list.Count > max ? list.Skip(list.Count - max) : list;

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryGetUInt(JsonElement element, string name, out uint result)
    {
        result = 0;
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out result);
    }
}
