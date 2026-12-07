namespace DeskNotifier.Plugins.Mail2000.Imap;

/// <summary>信箱主機的唯讀介面：只讀資料夾和信件的摘要，不改信箱，也不下載內文。</summary>
internal interface IMailServer : IDisposable
{
    Task SignInAsync(string host, string account, string password, CancellationToken ct);

    Task<IReadOnlyList<MailFolder>> ListFoldersAsync(CancellationToken ct);

    Task<FolderPosition> GetPositionAsync(string folder, CancellationToken ct);

    // 只回傳 UID >= fromUid 的，最多 limit 封（UID 最大的那幾封），UID 由小到大
    Task<IReadOnlyList<MailSummary>> FetchNewAsync(string folder, uint fromUid, int limit, CancellationToken ct);

    // 資料夾不存在或打不開時回傳 null。找不到的 UID 不在 States 裡
    Task<FolderStates?> GetStatesAsync(string folder, IReadOnlyCollection<uint> uids, CancellationToken ct);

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

internal sealed record FolderStates(uint UidValidity, IReadOnlyDictionary<uint, MailState> States);

/// <summary>某個自建資料夾打不開（GetPositionAsync、FetchNewAsync）。MailPoller 接住後跳過那個資料夾。</summary>
internal sealed class FolderUnavailableException(string folder, Exception inner)
    : Exception($"資料夾打不開：{folder}", inner)
{
    public string Folder { get; } = folder;
}
