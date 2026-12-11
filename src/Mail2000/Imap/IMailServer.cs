namespace DeskNotifier.Plugins.Mail2000.Imap;

/// <summary>信箱主機的唯讀介面：只讀資料夾、信件的摘要和要跳通知的那幾封的內文開頭，不改信箱。</summary>
internal interface IMailServer : IDisposable
{
    Task SignInAsync(string host, string account, string password, CancellationToken ct);

    Task<IReadOnlyList<MailFolder>> ListFoldersAsync(CancellationToken ct);

    Task<FolderPosition> GetPositionAsync(string folder, CancellationToken ct);

    // 只回傳 UID >= fromUid 的，最多 limit 封（UID 最大的那幾封），UID 由小到大
    Task<IReadOnlyList<MailSummary>> FetchNewAsync(string folder, uint fromUid, int limit, CancellationToken ct);

    // 資料夾不存在或打不開時回傳 null。找不到的 UID 不在 States 裡
    Task<FolderStates?> GetStatesAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 只對要跳通知的信呼叫。資料夾打不開時回傳 null。找不到的 UID 不在結果裡
    Task<IReadOnlyDictionary<uint, MailStructure>?> GetStructuresAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct);

    // 抓文字段落的前 maxBytes 個 bytes，解碼成文字，不會把信標成已讀。主機不給這封時回傳 null
    Task<FetchedText?> FetchTextAsync(string folder, uint uid, MailTextPart part, int maxBytes, CancellationToken ct);

    // 加上或拿掉已讀記號。資料夾打不開，或 UIDVALIDITY 和 uidValidity 不一樣（重建過）時不改，回傳 false
    Task<bool> SetSeenAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, bool seen, CancellationToken ct);

    // 送 LOGOUT 再關連線，最多等 5 秒，失敗不丟例外。只有「載入清單」用；Session 的連線不登出，直接 Dispose
    Task SignOutAsync(CancellationToken ct);
}

internal enum FolderRole { Normal, Inbox, Trash, Junk, Sent, Drafts }

internal sealed record MailFolder(string FullName, string Name, string? ParentFullName, FolderRole Role, bool CanOpen);

internal sealed record FolderPosition(uint UidValidity, uint UidNext);

internal sealed record MailSummary(
    uint Uid, string? MessageId, string? FromName, string? FromAddress, string? Subject,
    DateTimeOffset? SentAt, DateTimeOffset ReceivedAt, bool IsSeen, bool IsDeleted);

internal sealed record MailState(bool IsSeen, bool IsDeleted);

/// <param name="Text">要顯示的文字段落：有 text/plain 用 text/plain，沒有才用 text/html。都沒有是 null。</param>
/// <param name="Attachments">Content-Disposition 是 attachment 的段落，內嵌的圖片不算。</param>
internal sealed record MailStructure(MailTextPart? Text, IReadOnlyList<MailAttachment> Attachments);

/// <param name="Section">IMAP 的段落編號，例如 "1.2"。只有一個段落的信是 "TEXT"。</param>
/// <param name="TransferEncoding">Content-Transfer-Encoding，例如 base64。沒有時是 null。</param>
/// <param name="Octets">段落編碼後的大小。</param>
internal sealed record MailTextPart(string Section, bool IsHtml, string? Charset, string? TransferEncoding, long Octets);

/// <param name="Size">解碼後的大小，估算的。主機沒給時是 null。</param>
internal sealed record MailAttachment(string Name, long? Size);

/// <param name="Bytes">從主機抓了幾個 bytes，解碼前的。</param>
internal sealed record FetchedText(string Text, int Bytes);

internal sealed record FolderStates(uint UidValidity, IReadOnlyDictionary<uint, MailState> States);

/// <summary>某個自建資料夾打不開（GetPositionAsync、FetchNewAsync）。MailPoller 接住後跳過那個資料夾。</summary>
internal sealed class FolderUnavailableException(string folder, Exception inner)
    : Exception($"資料夾打不開：{folder}", inner)
{
    public string Folder { get; } = folder;
}
