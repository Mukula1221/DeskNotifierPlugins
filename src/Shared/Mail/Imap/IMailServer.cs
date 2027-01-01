using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.Plugins.Mail.SignIn;

namespace DeskNotifier.Plugins.Mail.Imap;

/// <summary>
/// 信箱主機的動作。讀信一律用唯讀，只有 <see cref="SetSeenAsync"/>、<see cref="MoveAsync"/>、<see cref="CopyAsync"/>、<see cref="DeleteAsync"/> 和
/// <see cref="MarkDeletedAsync"/> 會改信箱，要使用者打開對應的開關才會用到。
/// </summary>
internal interface IMailServer : IDisposable
{
    Task SignInAsync(string host, string account, MailCredential credential, CancellationToken ct);

    Task<IReadOnlyList<MailFolder>> ListFoldersAsync(CancellationToken ct);

    Task<FolderPosition> GetPositionAsync(string folder, CancellationToken ct);

    // 只回傳 UID >= fromUid 的，最多 limit 封（UID 最大的那幾封），UID 由小到大
    Task<IReadOnlyList<MailSummary>> FetchNewAsync(string folder, uint fromUid, int limit, CancellationToken ct);

    // 這幾封裡哪些在 Gmail 的這幾個分頁，tabs 是搜尋用的名稱，例如 promotions。主機拒絕時回傳 null
    Task<IReadOnlySet<uint>?> FindInTabsAsync(string folder, IReadOnlyCollection<uint> uids, IReadOnlyList<string> tabs, CancellationToken ct);

    // 資料夾不存在或打不開時回傳 null。找不到的 UID 不在 States 裡
    Task<FolderStates?> GetStatesAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 只對要跳通知的信呼叫。資料夾打不開時回傳 null。找不到的 UID 不在結果裡
    Task<IReadOnlyDictionary<uint, MailStructure>?> GetStructuresAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 抓文字段落的前 maxBytes 個 bytes，解碼成文字，不會把信標成已讀。主機不給這封時回傳 null
    Task<FetchedText?> FetchTextAsync(string folder, uint uid, MailTextPart part, int maxBytes, CancellationToken ct);

    // 下載一個附件，解碼後邊抓邊寫，不會把信標成已讀。資料夾打不開、重建過或沒有這封信時回傳 false，什麼都沒寫
    Task<bool> SaveAttachmentAsync(TrackedMail mail, string section, string? transferEncoding, Stream destination, CancellationToken ct);

    // 用 Message-ID 找信，新的在前面。可能不只一封：Message-ID 是寄件人寫的，別人可以寫一樣的。資料夾打不開或沒有時是空的
    Task<IReadOnlyList<TrackedMail>> FindAsync(string folder, string messageId, CancellationToken ct);

    // 加上或拿掉已讀記號。資料夾打不開，或 UIDVALIDITY 和 uidValidity 不一樣（重建過）時不改，回傳 false
    Task<bool> SetSeenAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, bool seen, CancellationToken ct);

    // 還在、沒有刪除記號的信：UID 對 Message-ID 的雜湊，沒有 Message-ID 是 null。資料夾打不開或重建過時回傳 null
    Task<IReadOnlyDictionary<uint, string?>?> IdentifyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 和 IdentifyAsync 一樣，看 since 之後才放進來的每一封。用來找剛複製過去的
    Task<IReadOnlyDictionary<uint, string?>?> IdentifySinceAsync(string folder, FolderPosition since, CancellationToken ct);

    // 這個主機要怎麼搬信，登入之後才知道
    MoveWay MoveWay { get; }

    // 用一個指令把這幾封搬到 target。下指令之前先呼叫 beforeMoving，說還在的是哪幾封（UID 對 Message-ID 的雜湊）
    // 回傳原本的 UID 對新的 UID，主機沒說的不在裡面。資料夾打不開、重建過（沒有呼叫 beforeMoving）或主機拒絕時回傳 null
    Task<IReadOnlyDictionary<uint, uint>?> MoveAsync(
        string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, Action<IReadOnlyDictionary<uint, string?>> beforeMoving, CancellationToken ct);

    // 複製到 target，原本的不動。資料夾打不開、重建過或主機拒絕時回傳 false
    // 回傳 true 只代表主機沒有拒絕：主機沒有 UIDPLUS 時，MailKit 找不到信也會回報成功。要用 IdentifySinceAsync 確認真的複製了
    Task<bool> CopyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, CancellationToken ct);

    // 永久刪掉這幾封，呼叫之前一定要確認別的地方有同一封。資料夾打不開、重建過或主機拒絕時回傳 false
    // 主機沒有 UIDPLUS 時，要先拿掉別的信的刪除記號，清完再放回去。拿掉之前先用 beforeClearing 說是哪幾封，中間斷線才放得回去
    Task<bool> DeleteAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, Action<IReadOnlyList<uint>> beforeClearing, CancellationToken ct);

    // 把刪除記號放回去。資料夾打不開或重建過時不做
    Task MarkDeletedAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 送 LOGOUT 再關連線，最多等 5 秒，失敗不丟例外。只有「載入清單」用；Session 的連線不登出，直接 Dispose
    Task SignOutAsync(CancellationToken ct);
}

/// <summary><see cref="Virtual"/> 是「所有郵件」「已加星號」這種，裡面都是別的資料夾已經有的信。</summary>
internal enum FolderRole { Normal, Inbox, Trash, Junk, Sent, Drafts, Virtual }

/// <summary>怎麼把信搬到別的資料夾。</summary>
internal enum MoveWay
{
    /// <summary>沒有移動的指令：複製，找到了才刪掉原本那封。</summary>
    Copy,

    /// <summary>有移動的指令。</summary>
    Move,

    /// <summary>Gmail 沒有移動的指令。每個資料夾看到的是同一封信，從垃圾桶刪掉就救不回來，所以不搬。</summary>
    None,
}

internal sealed record MailFolder(string FullName, string Name, string? ParentFullName, FolderRole Role, bool CanOpen);

internal sealed record FolderPosition(uint UidValidity, uint UidNext);

internal sealed record MailSummary(
    uint Uid, string? MessageId, string? FromName, string? FromAddress, string? Subject,
    DateTimeOffset? SentAt, DateTimeOffset ReceivedAt, bool IsSeen, bool IsDeleted)
{
    /// <summary>Gmail 網頁版網址用的編號。不是 Gmail 是 null。</summary>
    public ulong? GmailId { get; init; }
}

internal sealed record MailState(bool IsSeen, bool IsDeleted);

/// <param name="Text">要顯示的文字段落：有 text/plain 用 text/plain，沒有才用 text/html。都沒有是 null。</param>
/// <param name="Attachments">Content-Disposition 是 attachment 的段落，內嵌的圖片不算。</param>
internal sealed record MailStructure(MailTextPart? Text, IReadOnlyList<MailAttachment> Attachments);

/// <param name="Section">IMAP 的段落編號，例如 "1.2"。只有一個段落的信是 "TEXT"。</param>
/// <param name="TransferEncoding">Content-Transfer-Encoding，例如 base64。沒有時是 null。</param>
/// <param name="Octets">段落編碼後的大小。</param>
internal sealed record MailTextPart(string Section, bool IsHtml, string? Charset, string? TransferEncoding, long Octets);

/// <param name="Size">解碼後的大小，估算的。主機沒給時是 null。</param>
internal sealed record MailAttachment(string Name, long? Size)
{
    /// <summary>IMAP 的段落編號，例如 "2"。</summary>
    public string Section { get; init; } = "";

    /// <summary>Content-Transfer-Encoding，例如 base64。沒有時是 null。</summary>
    public string? TransferEncoding { get; init; }

    /// <summary>寄信的程式寫的 Content-MD5，十六進位。多數的信沒有，文字檔的也不拿，是 null。</summary>
    public string? Md5 { get; init; }
}

/// <param name="Bytes">從主機抓了幾個 bytes，解碼前的。</param>
internal sealed record FetchedText(string Text, int Bytes);

internal sealed record FolderStates(uint UidValidity, IReadOnlyDictionary<uint, MailState> States);

/// <summary>某個自建資料夾打不開（GetPositionAsync、FetchNewAsync）。MailPoller 接住後跳過那個資料夾。</summary>
internal sealed class FolderUnavailableException(string folder, Exception inner)
    : Exception($"資料夾打不開：{folder}", inner)
{
    public string Folder { get; } = folder;
}
