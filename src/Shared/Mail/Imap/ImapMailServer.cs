using System.Net.Security;
using System.Text;
using DeskNotifier.Plugins.Mail.Rules;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using MimeKit.IO.Filters;
using MimeKit.Utils;

namespace DeskNotifier.Plugins.Mail.Imap;

internal sealed class ImapMailServer : IMailServer
{
    public const int DefaultPort = 993;

    // 附件一次抓多少，解碼前的
    private const int PieceBytes = 512 * 1024;

    private const MessageSummaryItems SummaryItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate
        | MessageSummaryItems.Flags;

    // ENVELOPE 裡沒標明編碼的中文，MailKit 解不開 UTF-8 就當成 iso-8859-1，所以另外抓原始的標頭自己解
    private static readonly HeaderSet RawHeaders = new([HeaderId.Subject, HeaderId.From]);

    // 沒標明編碼的主旨、寄件者和內文：先試 UTF-8，不行再用 big5。台灣的舊郵件系統常直接放 big5
    private static readonly Encoding Big5;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly ImapClient _client = new() { Timeout = 30_000 };
    private readonly int _port;

    // big5 這類舊的編碼，.NET 預設不認得，要先登記才拿得到
    static ImapMailServer()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Big5 = Encoding.GetEncoding("big5");
    }

    public ImapMailServer() : this(DefaultPort)
    {
    }

    // certificateCheck 只給測試，null 代表用系統預設的檢查
    public ImapMailServer(int port, RemoteCertificateValidationCallback? certificateCheck = null)
    {
        _port = port;
        if (certificateCheck is not null)
        {
            _client.ServerCertificateValidationCallback = certificateCheck;
        }
    }

    // 只給測試：縮短逾時，不用真的等 30 秒
    internal int TimeoutMilliseconds
    {
        set => _client.Timeout = value;
    }

    private bool IsGmail => _client.Capabilities.Contains(ImapCapability.GMailExt1);

    public async Task SignInAsync(string host, string account, string password, CancellationToken ct)
    {
        await _client.ConnectAsync(host, _port, SecureSocketOptions.SslOnConnect, ct);

        // MailKit 用 SASL 登入失敗後，會自動改用 LOGIN 再送一次密碼，可能讓帳號被鎖住。清掉 SASL 就只會送一次
        _client.AuthenticationMechanisms.Clear();
        await _client.AuthenticateAsync(account, password, ct);
    }

    public async Task<IReadOnlyList<MailFolder>> ListFoldersAsync(CancellationToken ct)
    {
        var result = new List<MailFolder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in _client.PersonalNamespaces)
        {
            // MailKit 用「LIST "" "<開頭>*"」一次列出所有層，不用再逐層往下找
            foreach (var folder in await _client.GetFoldersAsync(root, cancellationToken: ct))
            {
                // 個人 namespace 的開頭是空字串時，LIST 也會列出別人共用的資料夾，只通知自己的
                if (IsSharedByOthers(folder.FullName))
                {
                    continue;
                }

                // 有的主機會重複列同一個資料夾，用完整名稱去重
                if (!seen.Add(folder.FullName))
                {
                    continue;
                }

                var attributes = folder.Attributes;
                result.Add(new MailFolder(
                    folder.FullName, folder.Name, ParentOf(folder), RoleOf(folder),
                    !attributes.HasFlag(FolderAttributes.NoSelect) && !attributes.HasFlag(FolderAttributes.NonExistent)));
            }
        }

        // 個人 namespace 是「INBOX.」的主機，列出來的都是 INBOX 底下的資料夾，收件夾本身不在裡面
        if (seen.Add(_client.Inbox.FullName))
        {
            result.Insert(0, new MailFolder(_client.Inbox.FullName, _client.Inbox.Name, null, FolderRole.Inbox, true));
        }

        return result;
    }


    public async Task<FolderPosition> GetPositionAsync(string folder, CancellationToken ct)
    {
        try
        {
            var target = await _client.GetFolderAsync(folder, ct);

            // 重用的連線上，上一輪 EXAMINE 的資料夾還開著。RFC 3501 不建議對開著的資料夾 STATUS，有的主機會回舊的 UIDNEXT
            // 改成重新 EXAMINE：EXAMINE 是唯讀的，主機不會刪信，回應裡的 UIDNEXT 也是最新的
            if (target.IsOpen)
            {
                await OpenReadOnlyAsync(folder, ct);
                return new FolderPosition(target.UidValidity, target.UidNext?.Id ?? 1);
            }

            await target.StatusAsync(StatusItems.UidNext | StatusItems.UidValidity, ct);
            return new FolderPosition(target.UidValidity, target.UidNext?.Id ?? 1);
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            throw new FolderUnavailableException(folder, error);
        }
    }

    public async Task<IReadOnlyList<MailSummary>> FetchNewAsync(
        string folder, uint fromUid, int limit, CancellationToken ct)
    {
        IMailFolder target;
        try
        {
            target = await OpenReadOnlyAsync(folder, ct);
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            throw new FolderUnavailableException(folder, error);
        }

        // 資料夾裡的新信比 limit 多的話，只抓最後面那幾封，不然第一次連線會把整個資料夾的信都抓下來
        var uidNext = target.UidNext?.Id ?? fromUid;
        var start = (uint)Math.Max(Math.Max(fromUid, 1L), (long)uidNext - limit);
        IList<IMessageSummary> summaries;
        try
        {
            summaries = await target.FetchAsync(
                new UniqueIdRange(new UniqueId(start), UniqueId.MaxValue), new FetchRequest(IsGmail ? SummaryItems | MessageSummaryItems.GMailMessageId : SummaryItems) { Headers = RawHeaders }, ct);
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            throw new FolderUnavailableException(folder, error);
        }

        // 沒有新信時，IMAP 的「UID N:*」仍然會回傳最後一封舊信，要丟掉
        return
        [
            .. summaries
                .Where(s => s.UniqueId.Id >= fromUid)
                .OrderBy(s => s.UniqueId.Id)
                .TakeLast(limit)
                .Select(ToSummary),
        ];
    }

    public async Task<IReadOnlySet<uint>?> FindInTabsAsync(string folder, IReadOnlyCollection<uint> uids, IReadOnlyList<string> tabs, CancellationToken ct)
    {
        try
        {
            var target = await _client.GetFolderAsync(folder, ct);
            if (!target.IsOpen) await target.OpenAsync(FolderAccess.ReadOnly, ct);

            var found = new HashSet<uint>();
            foreach (var tab in tabs)
            {
                var query = SearchQuery.Uids(IdsOf(uids)).And(SearchQuery.GMailRawSearch($"category:{tab}"));
                found.UnionWith((await target.SearchAsync(query, ct)).Select(uid => uid.Id));
            }

            return found;
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }
    }

    public async Task<FolderStates?> GetStatesAsync(
        string folder, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        IMailFolder target;
        try
        {
            target = await OpenReadOnlyAsync(folder, ct);
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }

        var states = new Dictionary<uint, MailState>();
        if (uids.Count > 0)
        {
            var ids = uids.Distinct().Order().Select(uid => new UniqueId(uid)).ToList();
            IList<IMessageSummary> summaries;
            try
            {
                summaries = await target.FetchAsync(ids, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct);
            }
            catch (Exception error) when (IsFolderProblem(error))
            {
                return null;
            }

            foreach (var summary in summaries)
            {
                states[summary.UniqueId.Id] = ToState(summary);
            }
        }

        return new FolderStates(target.UidValidity, states);
    }

    public async Task<IReadOnlyDictionary<uint, MailStructure>?> GetStructuresAsync(
        string folder, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        var result = new Dictionary<uint, MailStructure>();
        if (uids.Count == 0) return result;

        try
        {
            var target = await OpenReadOnlyAsync(folder, ct);
            var ids = uids.Distinct().Order().Select(uid => new UniqueId(uid)).ToList();
            foreach (var summary in await target.FetchAsync(ids, MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct))
            {
                result[summary.UniqueId.Id] = ToStructure(summary);
            }
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }

        return result;
    }

    public async Task<FetchedText?> FetchTextAsync(string folder, uint uid, MailTextPart part, int maxBytes, CancellationToken ct)
    {
        byte[] raw;
        try
        {
            var target = await _client.GetFolderAsync(folder, ct);
            if (!target.IsOpen) await target.OpenAsync(FolderAccess.ReadOnly, ct);

            // MailKit 用 BODY.PEEK 抓，不會把信標成已讀
            await using var stream = await target.GetStreamAsync(new UniqueId(uid), part.Section, 0, maxBytes, ct);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, ct);
            raw = copy.ToArray();
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }

        return new FetchedText(Decode(raw, part), raw.Length);
    }

    // 只抓了開頭，最後一個字可能被切一半，會變成 U+FFFD
    internal static string Decode(byte[] raw, MailTextPart part)
    {
        var encoding = MimeUtils.TryParse(part.TransferEncoding ?? "", out ContentEncoding parsed) ? parsed : ContentEncoding.Unspecified;
        var decoded = DecoderFilter.Create(encoding).Flush(raw, 0, raw.Length, out var start, out var length);
        if (string.IsNullOrWhiteSpace(part.Charset))
        {
            // 沒標明編碼：UTF-8 解得開就是 UTF-8，不然當成 big5
            return (IsUtf8(decoded, start, length) ? Encoding.UTF8 : Big5).GetString(decoded, start, length);
        }

        return CharsetOf(part.Charset).GetString(decoded, start, length);
    }

    // 只抓了開頭時，最後一個字可能被切一半，不能因為這樣就判定不是 UTF-8，所以結尾那半個字不看
    private static bool IsUtf8(byte[] bytes, int start, int length)
    {
        var end = start + length;
        var cut = end;
        for (var i = end - 1; i >= Math.Max(start, end - 3); i--)
        {
            if ((bytes[i] & 0xC0) == 0x80) continue;
            var size = bytes[i] >= 0xF0 ? 4 : bytes[i] >= 0xE0 ? 3 : bytes[i] >= 0xC0 ? 2 : 1;
            if (end - i < size) cut = i;
            break;
        }

        try
        {
            StrictUtf8.GetCharCount(bytes, start, cut - start);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    // 看不懂的 charset 當成 UTF-8
    private static Encoding CharsetOf(string charset)
    {
        try
        {
            return Encoding.GetEncoding(charset.Trim(), EncoderFallback.ReplacementFallback, new DecoderReplacementFallback("\uFFFD"));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    private static MailStructure ToStructure(IMessageSummary summary)
    {
        // 兩種都有時用 HTML。Gmail 和電子報的純文字版本是程式自動轉的，粗體變成 *字*，連結變成一長串網址
        var text = (BodyPartBasic?)summary.HtmlBody ?? summary.TextBody;
        var part = text is null
            ? null
            : new MailTextPart(
                text.PartSpecifier.Length == 0 ? "TEXT" : text.PartSpecifier, summary.HtmlBody is not null, text.ContentType.Charset,
                text.ContentTransferEncoding, text.Octets);

        var attachments = summary.Attachments.Select(a => new MailAttachment(
            a.FileName ?? a.ContentType.Name ?? "",
            string.Equals(a.ContentTransferEncoding, "base64", StringComparison.OrdinalIgnoreCase) ? a.Octets * 3 / 4 : a.Octets)
        {
            Section = a.PartSpecifier.Length == 0 ? "TEXT" : a.PartSpecifier, TransferEncoding = a.ContentTransferEncoding, Md5 = a.ContentType.IsMimeType("text", "*") ? null : ToHex(a.ContentMd5),
        });
        return new MailStructure(part, [.. attachments]);
    }

    // 信裡寫的是 base64，使用者比對時看的是十六進位。文字檔的不拿：標準規定先把換行換成 CRLF 再算，和存下來的檔案不一定一樣
    private static string? ToHex(string? md5)
    {
        var bytes = new byte[16];
        return md5 is not null && Convert.TryFromBase64String(md5.Trim(), bytes, out var length) && length == bytes.Length ? Convert.ToHexStringLower(bytes) : null;
    }

    public async Task<bool> SaveAttachmentAsync(TrackedMail mail, string section, string? transferEncoding, Stream destination, CancellationToken ct)
    {
        var encoding = MimeUtils.TryParse(transferEncoding ?? "", out ContentEncoding parsed) ? parsed : ContentEncoding.Unspecified;
        var decoder = DecoderFilter.Create(encoding);
        var raw = new byte[PieceBytes];
        var at = 0;
        try
        {
            var source = await OpenReadOnlyAsync(mail.Folder, ct);
            if (source.UidValidity != mail.UidValidity) return false;

            // 一次抓一段，幾十 MB 的附件才不會整個放在記憶體。MailKit 用 BODY.PEEK 抓，不會把信標成已讀
            while (true)
            {
                int length;
                await using (var piece = await source.GetStreamAsync(new UniqueId(mail.Uid), section, at, PieceBytes, ct)) length = await piece.ReadAtLeastAsync(raw, PieceBytes, throwOnEndOfStream: false, ct);
                var isLast = length < PieceBytes;
                var decoded = isLast ? decoder.Flush(raw, 0, length, out var start, out var count) : decoder.Filter(raw, 0, length, out start, out count);
                await destination.WriteAsync(decoded.AsMemory(start, count), ct);
                if (isLast) return true;
                at += PieceBytes;
            }
        }
        catch (Exception error) when (at == 0 && (IsFolderProblem(error) || error is MessageNotFoundException))
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<TrackedMail>> FindAsync(string folder, string messageId, CancellationToken ct)
    {
        try
        {
            var target = await OpenReadOnlyAsync(folder, ct);
            var found = await target.SearchAsync(SearchQuery.HeaderContains("Message-ID", messageId), ct);
            if (found.Count == 0) return [];

            // 主機找的是「包含這段文字」的，別人的 Message-ID 前後多幾個字也會找到
            var wanted = MailRules.HashMessageId(messageId);
            var mails = await target.FetchAsync(found, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ct);
            return [.. mails.Where(m => MailRules.HashMessageId(m.Envelope?.MessageId) == wanted).Select(m => m.UniqueId.Id).OrderDescending().Select(uid => new TrackedMail(folder, target.UidValidity, uid))];
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return [];
        }
    }

    public async Task SignOutAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(quit: true, timeout.Token);
            }
        }
        catch (Exception)
        {
            // 登出只是客氣一下，主機不回應或連線已斷都不影響結果，連線照樣關掉
        }
        finally
        {
            _client.Dispose();
        }
    }

    public Task<bool> SetSeenAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, bool seen, CancellationToken ct) =>
        ChangeAsync(folder, uidValidity, target => FlagAsync(target, uids, seen ? StoreAction.Add : StoreAction.Remove, MessageFlags.Seen, ct), ct);

    public async Task<IReadOnlyDictionary<uint, string?>?> IdentifyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct) =>
        uids.Count == 0 ? new Dictionary<uint, string?>() : await IdentifyAsync(folder, uidValidity, IdsOf(uids), 0, ct);

    // 沒有更新的信時，IMAP 的「UID N:*」仍然會回傳最後一封舊信，要丟掉
    public Task<IReadOnlyDictionary<uint, string?>?> IdentifySinceAsync(string folder, FolderPosition since, CancellationToken ct) =>
        IdentifyAsync(folder, since.UidValidity, new UniqueIdRange(new UniqueId(since.UidNext), UniqueId.MaxValue), since.UidNext, ct);

    private async Task<IReadOnlyDictionary<uint, string?>?> IdentifyAsync(string folder, uint uidValidity, IList<UniqueId> uids, uint fromUid, CancellationToken ct)
    {
        try
        {
            var target = await OpenReadOnlyAsync(folder, ct);
            if (target.UidValidity != uidValidity) return null;

            var summaries = await target.FetchAsync(uids, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags, ct);
            return summaries.Where(s => s.UniqueId.Id >= fromUid && !ToState(s).IsDeleted)
                .ToDictionary(s => s.UniqueId.Id, s => MailRules.HashMessageId(s.Envelope?.MessageId));
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }
    }

    public MoveWay MoveWay =>
        _client.Capabilities.Contains(ImapCapability.Move) ? MoveWay.Move : IsGmail ? MoveWay.None : MoveWay.Copy;

    public async Task<IReadOnlyDictionary<uint, uint>?> MoveAsync(
        string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, Action<IReadOnlyDictionary<uint, string?>> beforeMoving, CancellationToken ct)
    {
        try
        {
            var destination = await _client.GetFolderAsync(target, ct);
            var moved = new Dictionary<uint, uint>();
            var isOpen = await ChangeAsync(folder, uidValidity, async source =>
            {
                var summaries = await source.FetchAsync(IdsOf(uids), MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags, ct);
                var here = summaries.Where(s => !ToState(s).IsDeleted).ToDictionary(s => s.UniqueId.Id, s => MailRules.HashMessageId(s.Envelope?.MessageId));
                beforeMoving(here);
                if (here.Count == 0) return;

                foreach (var (from, to) in await source.MoveToAsync(IdsOf(here.Keys), destination, ct)) moved[from.Id] = to.Id;
            }, ct);
            return isOpen ? moved : null;
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return null;
        }
    }

    public async Task<bool> CopyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, CancellationToken ct)
    {
        try
        {
            var destination = await _client.GetFolderAsync(target, ct);
            var source = await OpenReadOnlyAsync(folder, ct);
            if (source.UidValidity != uidValidity) return false;

            await source.CopyToAsync(IdsOf(uids), new CopyRequest(destination), ct);
            return true;
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return false;
        }
    }

    public async Task<bool> DeleteAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, Action<IReadOnlyList<uint>> beforeClearing, CancellationToken ct)
    {
        try
        {
            return await ChangeAsync(folder, uidValidity, async target =>
            {
                if (!_client.Capabilities.Contains(ImapCapability.UidPlus))
                {
                    var others = (await target.SearchAsync(SearchQuery.Deleted, ct)).Select(uid => uid.Id).Except(uids).ToList();
                    if (others.Count > 0) beforeClearing(others);
                }

                await FlagAsync(target, uids, StoreAction.Add, MessageFlags.Deleted, ct);

                // 主機沒有 UIDPLUS 時，MailKit 會先拿掉別的信的刪除記號，清完再放回去
                await target.ExpungeAsync(IdsOf(uids), ct);
            }, ct);
        }
        catch (ImapCommandException)
        {
            return false;
        }
    }

    public Task MarkDeletedAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct) =>
        ChangeAsync(folder, uidValidity, target => FlagAsync(target, uids, StoreAction.Add, MessageFlags.Deleted, ct), ct);

    private static List<UniqueId> IdsOf(IEnumerable<uint> uids) => [.. uids.Distinct().Order().Select(uid => new UniqueId(uid))];

    private static Task FlagAsync(IMailFolder folder, IReadOnlyCollection<uint> uids, StoreAction action, MessageFlags flag, CancellationToken ct) =>
        folder.StoreAsync(IdsOf(uids), new StoreFlagsRequest(action, flag) { Silent = true }, ct);

    // 用可寫入的方式打開資料夾，做一件事。打不開或重建過時不做，回傳 false
    private async Task<bool> ChangeAsync(string folder, uint uidValidity, Func<IMailFolder, Task> change, CancellationToken ct)
    {
        IMailFolder target;
        try
        {
            target = await _client.GetFolderAsync(folder, ct);
            if (target.IsOpen) await target.CloseAsync(expunge: false, ct);
            await target.OpenAsync(FolderAccess.ReadWrite, ct);
        }
        catch (Exception error) when (IsFolderProblem(error))
        {
            return false;
        }

        try
        {
            if (target.UidValidity != uidValidity) return false;

            await change(target);
            return true;
        }
        finally
        {
            // 平常都用唯讀打開，改完馬上關掉，之後讀信才不會用到可寫入的資料夾
            if (target.IsOpen) await target.CloseAsync(expunge: false, ct);
        }
    }

    // 只關連線，不送 LOGOUT：主機沒回應時不能卡住
    public void Dispose() => _client.Dispose();

    private async Task<IMailFolder> OpenReadOnlyAsync(string folder, CancellationToken ct)
    {
        var target = await _client.GetFolderAsync(folder, ct);

        // 重新打開才會拿到最新的 UIDNEXT
        if (target.IsOpen)
        {
            await target.CloseAsync(expunge: false, ct);
        }

        await target.OpenAsync(FolderAccess.ReadOnly, ct);
        return target;
    }

    // 主機說「沒有這個資料夾」或「不給打開」。連線斷掉、逾時這類不算，要往上丟
    private static bool IsFolderProblem(Exception error) => error is FolderNotFoundException or ImapCommandException;

    private bool IsSharedByOthers(string fullName) =>
        _client.SharedNamespaces.Concat(_client.OtherNamespaces)
            .Any(ns => ns.Path.Length > 0 && fullName.StartsWith(ns.Path, StringComparison.Ordinal));

    // 從完整名稱推上層，不看主機列出來的順序
    private static string? ParentOf(IMailFolder folder)
    {
        var index = folder.FullName.LastIndexOf(folder.DirectorySeparator);
        return index > 0 ? folder.FullName[..index] : null;
    }

    private static FolderRole RoleOf(IMailFolder folder)
    {
        var attributes = folder.Attributes;
        return folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? FolderRole.Inbox
            : attributes.HasFlag(FolderAttributes.Trash) ? FolderRole.Trash
            : attributes.HasFlag(FolderAttributes.Junk) ? FolderRole.Junk
            : attributes.HasFlag(FolderAttributes.Sent) ? FolderRole.Sent
            : attributes.HasFlag(FolderAttributes.Drafts) ? FolderRole.Drafts
            : (attributes & (FolderAttributes.All | FolderAttributes.Flagged | FolderAttributes.Important)) != 0 ? FolderRole.Virtual
            : FolderRole.Normal;
    }

    private static MailState ToState(IMessageSummary summary) => new(
        summary.Flags?.HasFlag(MessageFlags.Seen) == true,
        summary.Flags?.HasFlag(MessageFlags.Deleted) == true);

    private static MailSummary ToSummary(IMessageSummary summary)
    {
        var envelope = summary.Envelope;
        var from = RawFrom(summary.Headers) ?? envelope?.From.Mailboxes.FirstOrDefault();
        var subject = summary.Headers?.FirstOrDefault(h => h.Id == HeaderId.Subject) is { } header
            ? header.GetValue(Big5).Trim()
            : envelope?.Subject;
        var state = ToState(summary);
        return new MailSummary(
            summary.UniqueId.Id, envelope?.MessageId, from?.Name, from?.Address, subject,
            envelope?.Date, summary.InternalDate ?? envelope?.Date ?? DateTimeOffset.UtcNow,
            state.IsSeen, state.IsDeleted) { GmailId = summary.GMailMessageId };
    }

    // 主機沒回標頭、或寄件者寫壞了解析不了，交給呼叫端改用 ENVELOPE 的
    // big5 的第二個 byte 可能是英文字母，交給 MimeKit 一個字一個字解會切壞，所以整串先解成文字再解析
    private static MailboxAddress? RawFrom(HeaderList? headers)
    {
        if (headers?.FirstOrDefault(h => h.Id == HeaderId.From) is not { } from) return null;
        var raw = from.RawValue;
        var text = (IsUtf8(raw, 0, raw.Length) ? Encoding.UTF8 : Big5).GetString(raw);
        return InternetAddressList.TryParse(text, out var list) ? list.Mailboxes.FirstOrDefault() : null;
    }
}
