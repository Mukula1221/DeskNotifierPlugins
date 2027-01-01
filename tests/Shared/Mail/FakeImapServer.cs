using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace DeskNotifier.Plugins.Mail.Tests;

internal sealed record FakeMail(
    uint Uid,
    string? Subject = "hello",
    string? FromName = "Amy",
    string? FromAddress = "amy@example.com",
    string? MessageId = null,
    DateTimeOffset? SentAt = null,
    DateTimeOffset? ReceivedAt = null,
    bool Seen = false,
    bool Deleted = false,
    FakePart? Body = null,
    bool BodyRefused = false,
    string? HeaderCharset = null,
    string[]? Categories = null,
    ulong GmailId = 0);

/// <summary>
/// 信的一個段落。<see cref="Wire"/> 是編碼後、主機傳出去的樣子，只能有 ASCII。
/// 有 <see cref="Children"/> 的是 multipart，<see cref="Subtype"/> 是 MIXED 或 ALTERNATIVE。
/// </summary>
internal sealed record FakePart(
    string Type, string Subtype, string Wire = "", string Encoding = "7BIT", string? Charset = null,
    string? Disposition = null, string? FileName = null, IReadOnlyList<FakePart>? Children = null, string? Md5 = null)
{
    public static FakePart Text(string text, string subtype = "PLAIN", string charset = "UTF-8", string encoding = "BASE64")
    {
        var bytes = System.Text.Encoding.GetEncoding(charset).GetBytes(text);
        var wire = encoding switch
        {
            "BASE64" => Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks),
            "QUOTED-PRINTABLE" => QuotedPrintable(bytes),
            _ => System.Text.Encoding.ASCII.GetString(bytes),
        };
        return new FakePart("TEXT", subtype, wire, encoding, charset);
    }

    public static FakePart File(string type, string subtype, string name, int size, string disposition = "ATTACHMENT") =>
        new(type, subtype, Convert.ToBase64String(new byte[size]), "BASE64", Disposition: disposition, FileName: name);

    public static FakePart Multi(string subtype, params FakePart[] children) => new("MULTIPART", subtype, Children: children);

    public string Structure()
    {
        if (Children is not null) return $"({string.Concat(Children.Select(c => c.Structure()))} \"{Subtype}\")";

        var parameters = Charset is not null ? $"(\"CHARSET\" \"{Charset}\")" : FileName is not null ? $"(\"NAME\" \"{EncodedName}\")" : "NIL";
        var lines = Type == "TEXT" ? $" {Wire.Split('\n').Length}" : "";
        var disposition = Disposition is null ? "NIL" : $"(\"{Disposition}\" (\"FILENAME\" \"{EncodedName}\"))";
        return $"(\"{Type}\" \"{Subtype}\" {parameters} NIL NIL \"{Encoding}\" {Wire.Length}{lines} {(Md5 is null ? "NIL" : $"\"{Md5}\"")} {disposition} NIL NIL)";
    }

    // 主機只能送 ASCII，中文檔名用 RFC 2047 的寫法
    private string EncodedName => FileName is null ? "" : $"=?UTF-8?B?{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(FileName))}?=";

    // 段落編號：最外層只有一個段落時是 1 或 TEXT，multipart 是 1、2、1.2 這種
    public FakePart? Find(string section)
    {
        if (Children is null) return section is "1" or "TEXT" ? this : null;
        var dot = section.IndexOf('.');
        var index = int.Parse(dot < 0 ? section : section[..dot], CultureInfo.InvariantCulture) - 1;
        if (index < 0 || index >= Children.Count) return null;
        var child = Children[index];
        return dot < 0 ? child : child.Find(section[(dot + 1)..]);
    }

    private static string QuotedPrintable(byte[] bytes)
    {
        var text = new StringBuilder();
        var column = 0;
        foreach (var b in bytes)
        {
            var piece = b is >= 33 and <= 126 and not (byte)'=' ? ((char)b).ToString() : $"={b:X2}";
            if (column + piece.Length > 75)
            {
                text.Append("=\r\n");
                column = 0;
            }

            text.Append(piece);
            column += piece.Length;
        }

        return text.ToString();
    }
}

internal sealed class FakeFolder(string name, string[] attributes)
{
    public string Name { get; } = name;
    public string[] Attributes { get; } = attributes;
    public uint UidValidity { get; set; } = 1;
    public List<FakeMail> Mails { get; } = [];

    // 打得開，但 UID FETCH 時主機回 NO
    public bool FetchRefused { get; set; }

    // 沒設定時是最大的 UID + 1
    public uint? UidNext { get; set; }

    // 主機不給複製進來
    public bool CopyRefused { get; set; }

    public uint EffectiveUidNext => UidNext ?? (Mails.Count == 0 ? 1 : Mails.Max(m => m.Uid) + 1);

    public FakeFolder Add(params FakeMail[] mails)
    {
        Mails.AddRange(mails);
        return this;
    }

    // 一次加一段連續編號的信，例如 100 到 350
    public FakeFolder AddRange(uint from, uint to)
    {
        for (var uid = from; uid <= to; uid++)
        {
            Mails.Add(new FakeMail(uid));
        }

        return this;
    }
}

// 只在本機執行的假信箱主機。資料夾、信件、旗標都由測試設定，收到的每一個指令都記在 Commands
internal sealed class FakeImapServer : IDisposable
{
    private const string Password = "right";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<FakeFolder> _folders = [];
    private FakeFolder? _selected;
    private bool _isWritable;

    public FakeImapServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = ServeAsync();
    }

    public int Port { get; }

    public ConcurrentQueue<string> Commands { get; } = new();

    public string Separator { get; set; } = "/";

    // 個人 namespace 的開頭。有些主機是 "INBOX."，所有使用者資料夾都在它底下
    public string NamespacePrefix { get; set; } = "";

    // 共用 namespace 的開頭，例如 "shared/"。null 代表主機沒有共用 namespace
    public string? SharedPrefix { get; set; }

    // 收到以這串開頭的指令就直接斷線，不回應
    public string? DropOn { get; set; }

    // 做完以這串開頭的指令才斷線，插件收不到結果。只斷一次，之後連得上
    public string? DropAfter { get; set; }

    // 真的主機不保證先列上層資料夾
    public bool ListsInReverse { get; set; }

    // 收到以這串開頭的指令後就不再回應，模擬指令執行到一半主機當掉
    public string? GoSilentOn { get; set; }

    // 模擬 VPN 斷掉：連線還在，但主機不再回應
    public bool IsSilent { get; set; }

    // 清掉信的時候，主機自己再放一份到這個資料夾，像網頁按了刪除
    public FakeFolder? KeepsExpungedIn { get; set; }

    // 複製出來的那封，收到時間變成複製的時間。IMAP 只說「應該」保留原本的
    public DateTimeOffset? CopiedAt { get; set; }

    // 複製時弄丟已讀記號
    public bool CopyLosesSeen { get; set; }

    // 像 Gmail：可以用網頁版的搜尋語法找信（X-GM-RAW），也給得出信件編號（X-GM-MSGID）
    public bool IsGmail { get; set; }

    // 用網頁版的搜尋語法時主機回 NO
    public bool GmailSearchRefused { get; set; }

    // 從垃圾桶移出來時，原本的標籤跟著回來。官方文件沒有寫會不會，兩種都要測
    public bool GmailRestoresLabels { get; set; } = true;

    // 主機沒有移動的指令
    public bool LacksMove { get; set; }

    // 主機不給移信
    public bool MoveRefused { get; set; }

    // 進垃圾桶之前在哪些資料夾，照 GmailId 記
    private readonly ConcurrentDictionary<ulong, List<FakeFolder>> _labels = new();

    // 這幾封剛到，搜尋還查不到。null 代表每一封都查得到
    public Func<FakeMail, bool>? IsIndexed { get; set; }

    // 不收 LOGIN 指令，要用 AUTHENTICATE。回給對方的原因放在這裡
    public string? LoginRefusal { get; set; }

    // 只收通行碼，不收密碼，像 Outlook
    public bool LacksPasswordSignIn { get; set; }

    // 收的通行碼
    public string? Token { get; set; }

    // 收了登入，之後的指令都拒絕。Outlook 沒有打開 IMAP，或登入的是別的帳號時會這樣
    public bool HasNoMailbox { get; set; }

    // 用通行碼登入時送來的內容，解開 base64 之後的
    public string? TokenMessage { get; private set; }

    public int SignInAttempts => Commands.Count(c => c.StartsWith("LOGIN ") || c.StartsWith("AUTHENTICATE "));

    public FakeFolder AddFolder(string name, params string[] attributes)
    {
        var folder = new FakeFolder(name, attributes);
        lock (_folders)
        {
            _folders.Add(folder);
        }

        return folder;
    }

    public void RemoveFolder(FakeFolder folder)
    {
        lock (_folders)
        {
            _folders.Remove(folder);
        }
    }

    public void Dispose() => _listener.Stop();

    // 開發工具會去連剛打開的 port，看是不是網站。只接一個連線的話會被它佔住，測試自己的連線等到逾時
    private async Task ServeAsync()
    {
        while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
    }

    private async Task ServeAsync(TcpClient connection)
    {
        using var tcp = connection;
        await using var tls = new SslStream(tcp.GetStream());
        await tls.AuthenticateAsServerAsync(TestCertificate.Create());
        using var reader = new StreamReader(tls, Encoding.ASCII);
        // Latin1 一個字對一個 byte，才送得出 HeaderCharset 的原始 byte
        await using var writer = new StreamWriter(tls, Encoding.Latin1) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync($"* OK [CAPABILITY {Capabilities}] ready");
        while (await reader.ReadLineAsync() is { } line)
        {
            var (tag, command) = (line.Split(' ')[0], line[(line.IndexOf(' ') + 1)..]);
            // MailKit 的指令編號是一個字母加數字，例如 A00000001。網頁請求的開頭是 GET
            if (tag is not [>= 'A' and <= 'Z', >= '0' and <= '9', ..]) return;

            Commands.Enqueue(command);
            if (GoSilentOn is not null && command.StartsWith(GoSilentOn, StringComparison.Ordinal))
            {
                IsSilent = true;
            }

            if (DropOn is not null && command.StartsWith(DropOn, StringComparison.Ordinal))
            {
                return;
            }

            if (IsSilent)
            {
                continue;
            }

            var replies = await ReplyAsync(tag, command, reader, writer);
            if (DropAfter is not null && command.StartsWith(DropAfter, StringComparison.Ordinal))
            {
                DropAfter = null;
                return;
            }

            foreach (var reply in replies)
            {
                await writer.WriteLineAsync(reply);
            }
        }
    }

    private async Task<string[]> ReplyAsync(string tag, string command, StreamReader reader, StreamWriter writer)
    {
        if (command == "AUTHENTICATE PLAIN")
        {
            await writer.WriteLineAsync("+ ");
            var plain = Encoding.UTF8.GetString(Convert.FromBase64String(await reader.ReadLineAsync() ?? ""));
            return [plain.EndsWith('\0' + Password, StringComparison.Ordinal) ? $"{tag} OK done" : $"{tag} NO refused"];
        }

        if (command.StartsWith("AUTHENTICATE XOAUTH2 ", StringComparison.Ordinal))
        {
            TokenMessage = Encoding.UTF8.GetString(Convert.FromBase64String(command.Split(' ')[2]));
            return [Token is not null && TokenMessage.EndsWith($"auth=Bearer {Token}\u0001\u0001", StringComparison.Ordinal) ? $"{tag} OK done" : $"{tag} NO AUTHENTICATE failed."];
        }

        if (command.StartsWith("AUTHENTICATE "))
        {
            await writer.WriteLineAsync("+ VXNlcm5hbWU6");
            await reader.ReadLineAsync();
            await writer.WriteLineAsync("+ UGFzc3dvcmQ6");
            var password = Encoding.ASCII.GetString(Convert.FromBase64String(await reader.ReadLineAsync() ?? ""));
            return [password == Password ? $"{tag} OK done" : $"{tag} NO refused"];
        }

        var words = Tokenize(command);
        if (HasNoMailbox && words[0] != "CAPABILITY") return [$"{tag} BAD User is authenticated but not connected."];

        return words[0] switch
        {
            "LOGIN" when LoginRefusal is not null => [$"{tag} NO {LoginRefusal}"],
            "LOGIN" => [command.Contains(Password) ? $"{tag} OK done" : $"{tag} NO refused"],
            "CAPABILITY" => [$"* CAPABILITY {Capabilities}", $"{tag} OK done"],
            "NAMESPACE" => [$"* NAMESPACE ((\"{NamespacePrefix}\" \"{Separator}\")) NIL {SharedNamespace()}", $"{tag} OK done"],
            "LIST" => [.. List(words), $"{tag} OK done"],
            "STATUS" => Status(tag, words),
            "EXAMINE" or "SELECT" => Select(tag, words),
            "CLOSE" => [$"{tag} OK done"],
            "UID" when words[1] == "FETCH" && _selected is { FetchRefused: true } => [$"{tag} NO fetch refused"],
            "UID" when words[1] == "FETCH" && BodySection(words) is { } section => FetchBody(tag, words, section),
            "UID" when words[1] == "FETCH" =>[.. Fetch(words), $"{tag} OK done"],
            "FETCH" => [.. FetchByPosition(words), $"{tag} OK done"],
            "UID" when words[1] == "SEARCH" && words.Contains("X-GM-RAW") && (GmailSearchRefused || !IsGmail) => [$"{tag} NO search refused"],
            "UID" when words[1] == "MOVE" => MoveMails(tag, words),
            "UID" when words[1] == "SEARCH" => [$"* SEARCH {string.Join(' ', Search(words).Select(m => m.Uid))}".TrimEnd(), $"{tag} OK done"],
            "UID" when words[1] == "STORE" => Store(tag, words),
            // 主機沒有 UIDPLUS 時，MailKit 先問這幾個 UID 排第幾，再照順位複製
            "SEARCH" when words[1] == "UID" => [$"* SEARCH {string.Join(' ', Positions(words[2]))}".TrimEnd(), $"{tag} OK done"],
            "COPY" => Copy(tag, words),
            "EXPUNGE" => [.. Expunge(), $"{tag} OK done"],
            "LOGOUT" => ["* BYE closing", $"{tag} OK done"],
            _ => [$"{tag} OK done"],
        };
    }

    // 真的 Outlook 主機登入前列出來的（2027-01-01 問到的）
    private string Capabilities => LacksPasswordSignIn ? "IMAP4 IMAP4rev1 AUTH=XOAUTH2 LOGINDISABLED SASL-IR UIDPLUS MOVE ID UNSELECT CHILDREN IDLE NAMESPACE LITERAL+" : "IMAP4rev1 AUTH=LOGIN AUTH=PLAIN LITERAL+ NAMESPACE SPECIAL-USE" + (IsGmail ? " X-GM-EXT-1 UNSELECT UIDPLUS" + (LacksMove ? "" : " MOVE") : "");

    private string SharedNamespace() => SharedPrefix is null ? "NIL" : $"((\"{SharedPrefix}\" \"{Separator}\"))";

    private IEnumerable<string> List(List<string> words)
    {
        // LIST [(選項)] 參考 樣式 [RETURN (...)]：只取參考和樣式
        var args = words.Skip(1).TakeWhile(w => w != "RETURN").Where(w => !w.StartsWith('(')).ToList();
        var pattern = args[0] + args[1];
        if (pattern.Length == 0)
        {
            // LIST "" "" 是在問階層分隔字元
            yield return $"* LIST (\\Noselect) \"{Separator}\" \"\"";
            yield break;
        }

        var wildcard = pattern[^1] is '*' or '%' ? pattern[^1] : (char?)null;
        var prefix = wildcard is null ? pattern : pattern[..^1];

        var folders = Snapshot();
        if (ListsInReverse)
        {
            folders.Reverse();
        }

        foreach (var folder in folders)
        {
            var wire = Encode(folder.Name);
            var matches = wildcard switch
            {
                null => wire == prefix,
                '*' => wire.StartsWith(prefix, StringComparison.Ordinal),
                _ => wire.StartsWith(prefix, StringComparison.Ordinal) && !wire[prefix.Length..].Contains(Separator),
            };
            if (!matches)
            {
                continue;
            }

            var hasChildren = Snapshot().Any(f => f.Name.StartsWith(folder.Name + Separator, StringComparison.Ordinal));
            var attributes = folder.Attributes.Append(hasChildren ? @"\HasChildren" : @"\HasNoChildren");
            yield return $"* LIST ({string.Join(' ', attributes)}) \"{Separator}\" \"{wire}\"";
        }
    }

    private string[] Status(string tag, List<string> words)
    {
        var folder = Find(words[1]);
        if (folder is null)
        {
            return [$"{tag} NO no such folder"];
        }

        return
        [
            $"* STATUS \"{words[1]}\" (MESSAGES {folder.Mails.Count} UIDNEXT {folder.EffectiveUidNext} UIDVALIDITY {folder.UidValidity})",
            $"{tag} OK done",
        ];
    }

    private string[] Select(string tag, List<string> words)
    {
        var folder = Find(words[1]);
        if (folder is null || folder.Attributes.Contains(@"\Noselect"))
        {
            return [$"{tag} NO not allowed"];
        }

        _selected = folder;
        _isWritable = words[0] == "SELECT";
        return
        [
            """* FLAGS (\Seen \Deleted)""", $"* {folder.Mails.Count} EXISTS", $"* OK [UIDVALIDITY {folder.UidValidity}] ok",
            $"* OK [UIDNEXT {folder.EffectiveUidNext}] ok",
            $"{tag} OK [{(words[0] == "EXAMINE" ? "READ-ONLY" : "READ-WRITE")}] done",
        ];
    }

    // 只認得 MailKit 清信件之前會問的：標成刪除的，扣掉這幾個 UID
    private List<FakeMail> Search(List<string> words)
    {
        if (words.IndexOf("X-GM-RAW") is > 0 and var raw)
        {
            // 只認得一個或用 OR 接起來的 category
            var wanted = words[raw + 1].Split(" OR ").Select(w => w.Replace("category:", "", StringComparison.Ordinal)).ToList();
            var among = words.IndexOf("UID", 1) is > 0 and var uid ? words[uid + 1] : "1:*";
            return
            [
                .. (_selected?.Mails ?? []).Where(m => IsIn(among, m.Uid) && IsIndexed?.Invoke(m) != false && m.Categories?.Any(wanted.Contains) == true).OrderBy(m => m.Uid),
            ];
        }

        if (words.IndexOf("X-GM-MSGID") is > 0 and var id)
            return [.. (_selected?.Mails ?? []).Where(m => m.GmailId == ulong.Parse(words[id + 1], CultureInfo.InvariantCulture)).OrderBy(m => m.Uid)];

        var text = string.Join(' ', words.Skip(2));        if (System.Text.RegularExpressions.Regex.Match(text, @"HEADER MESSAGE-ID ""?([^""\s)]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } header)
            return [.. (_selected?.Mails ?? []).Where(m => m.MessageId?.Contains(header.Groups[1].Value, StringComparison.Ordinal) == true).OrderBy(m => m.Uid)];

        var except = System.Text.RegularExpressions.Regex.Match(text, @"NOT \(?UID ([\d,:]+)");
        return [.. (_selected?.Mails ?? []).Where(m => m.Deleted && !(except.Success && IsIn(except.Groups[1].Value, m.Uid))).OrderBy(m => m.Uid)];
    }

    private string[] Store(string tag, List<string> words)
    {
        if (_selected is null || !_isWritable) return [$"{tag} NO read only"];

        var adds = words[3].StartsWith('+');
        var flags = string.Join(' ', words.Skip(4));
        if (words[3].StartsWith("+X-GM-LABELS", StringComparison.Ordinal))
        {
            // 標籤就是資料夾，加標籤等於在那個資料夾多一份
            foreach (var mail in _selected.Mails.Where(m => IsIn(words[2], m.Uid)).ToList())
            {
                foreach (var label in Snapshot().Where(f => Tokenize(flags.Trim('(', ')')).Contains(Encode(f.Name)) && f.Mails.All(m => m.GmailId != mail.GmailId))) AddCopy(label, mail);
            }

            return [$"{tag} OK done"];
        }

        for (var i = 0; i < _selected.Mails.Count; i++)
        {
            var mail = _selected.Mails[i];
            if (!IsIn(words[2], mail.Uid)) continue;
            if (flags.Contains(@"\Seen")) mail = mail with { Seen = adds };
            if (flags.Contains(@"\Deleted")) mail = mail with { Deleted = adds };
            _selected.Mails[i] = mail;
        }

        return [$"{tag} OK done"];
    }

    private string[] Copy(string tag, List<string> words)
    {
        if (Find(words[2]) is not { CopyRefused: false } target) return [$"{tag} NO not allowed"];

        var mails = (_selected?.Mails ?? []).OrderBy(m => m.Uid).ToList();
        foreach (var (low, high) in RangesOf(words[1]))
        {
            for (var position = low; position <= high && position <= mails.Count; position++) AddCopy(target, mails[(int)position - 1]);
        }

        return [$"{tag} OK done"];
    }

    // Gmail 的每個資料夾看到的是同一封信。進垃圾桶或垃圾郵件，其他資料夾就都看不到
    private string[] MoveMails(string tag, List<string> words)
    {
        if (_selected is not { } source || !_isWritable || MoveRefused || Find(words[3]) is not { } target) return [$"{tag} NO not allowed"];

        static bool Hides(FakeFolder folder) => folder.Attributes.Contains(@"\Trash") || folder.Attributes.Contains(@"\Junk");
        var moved = source.Mails.Where(m => IsIn(words[2], m.Uid)).OrderBy(m => m.Uid).ToList();
        var (from, to) = (new List<uint>(), new List<uint>());
        foreach (var mail in moved)
        {
            var places = IsGmail && Hides(target) ? Snapshot().Where(f => f.Mails.Any(m => m.GmailId == mail.GmailId)).ToList() : [source];
            if (IsGmail && Hides(target) && !Hides(source)) _labels[mail.GmailId] = places;
            from.Add(mail.Uid);
            to.Add(target.EffectiveUidNext);
            AddCopy(target, mail);
            foreach (var place in places.Where(p => p != target))
            {
                place.UidNext = place.EffectiveUidNext;
                place.Mails.RemoveAll(m => IsGmail ? m.GmailId == mail.GmailId : m == mail);
            }

            if (!IsGmail || !Hides(source) || Hides(target) || !_labels.TryRemove(mail.GmailId, out var labels)) continue;
            foreach (var label in labels.Where(f => f != target && (GmailRestoresLabels || f.Attributes.Contains(@"\All")))) AddCopy(label, mail);
        }

        return moved.Count == 0 ? [$"{tag} OK done"] : [$"* OK [COPYUID {target.UidValidity} {string.Join(',', from)} {string.Join(',', to)}] moved", $"{tag} OK done"];
    }

    private IEnumerable<int> Positions(string uids)
    {
        var mails = (_selected?.Mails ?? []).OrderBy(m => m.Uid).ToList();
        return Enumerable.Range(1, mails.Count).Where(position => IsIn(uids, mails[position - 1].Uid));
    }

    // 用過的 UID 不能再用，所以要記下一個是多少
    private void AddCopy(FakeFolder target, FakeMail mail)
    {
        var uid = target.EffectiveUidNext;
        target.Mails.Add(mail with { Uid = uid, ReceivedAt = CopiedAt ?? mail.ReceivedAt, Seen = mail.Seen && !CopyLosesSeen });
        target.UidNext = uid + 1;
    }

    private List<string> Expunge()
    {
        if (_selected is not { } folder || !_isWritable) return [];

        folder.UidNext = folder.EffectiveUidNext;
        var replies = new List<string>();
        var mails = folder.Mails.OrderBy(m => m.Uid).ToList();
        for (var i = 0; i < mails.Count;)
        {
            if (!mails[i].Deleted)
            {
                i++;
                continue;
            }

            if (KeepsExpungedIn is { } trash && trash != folder) AddCopy(trash, mails[i] with { Deleted = false });
            folder.Mails.Remove(mails[i]);
            mails.RemoveAt(i);
            replies.Add($"* {i + 1} EXPUNGE");
        }

        return replies;
    }

    private bool IsIn(string set, uint uid) => RangesOf(set).Any(r => uid >= r.Low && uid <= r.High);

    private List<(uint Low, uint High)> RangesOf(string set)
    {
        var maxUid = _selected is { Mails.Count: > 0 } folder ? folder.Mails.Max(m => m.Uid) : 0;
        return
        [
            .. set.Split(',').Select(part =>
            {
                var ends = part.Split(':').Select(e => e == "*" ? maxUid : uint.Parse(e)).ToArray();
                return (Low: ends.Min(), High: ends.Max());
            }),
        ];
    }

    // 和真的主機一樣：「N:*」的範圍包含最後一封信，就算它的 UID 比 N 小
    private IEnumerable<string> Fetch(List<string> words)
    {
        var mails = _selected?.Mails.OrderBy(m => m.Uid).ToList() ?? [];

        for (var index = 0; index < mails.Count; index++)
        {
            var mail = mails[index];
            if (IsIn(words[2], mail.Uid))
            {
                yield return $"* {index + 1} FETCH ({FetchItems(mail, words[3])})";
            }
        }
    }

    private IEnumerable<string> FetchByPosition(List<string> words)
    {
        var mails = _selected?.Mails.OrderBy(m => m.Uid).ToList() ?? [];
        var ends = words[1].Split(':').Select(e => e == "*" ? mails.Count : int.Parse(e, CultureInfo.InvariantCulture)).ToList();
        for (var position = ends[0]; position <= Math.Min(ends[^1], mails.Count); position++) yield return $"* {position} FETCH ({FetchItems(mails[position - 1], words[2])})";
    }

    private static readonly System.Text.RegularExpressions.Regex PeekPattern = new(@"BODY\.PEEK\[([^\]]*)\]<(\d+)\.(\d+)>");

    private static System.Text.RegularExpressions.Match? BodySection(List<string> words)
    {
        var match = PeekPattern.Match(string.Join(' ', words.Skip(3)));
        return match.Success ? match : null;
    }

    // 只回 ASCII，literal 的長度就是字數
    private string[] FetchBody(string tag, List<string> words, System.Text.RegularExpressions.Match section)
    {
        var uid = uint.Parse(words[2], CultureInfo.InvariantCulture);
        var mails = _selected?.Mails.OrderBy(m => m.Uid).ToList() ?? [];
        var index = mails.FindIndex(m => m.Uid == uid);
        if (index < 0) return [$"{tag} OK done"];
        if (mails[index].BodyRefused) return [$"{tag} NO body refused"];

        var part = (mails[index].Body ?? DefaultBody).Find(section.Groups[1].Value);
        var wire = part?.Wire ?? "";
        var offset = Math.Min(int.Parse(section.Groups[2].Value, CultureInfo.InvariantCulture), wire.Length);
        var count = Math.Min(int.Parse(section.Groups[3].Value, CultureInfo.InvariantCulture), wire.Length - offset);
        var piece = wire.Substring(offset, count);
        return [$"* {index + 1} FETCH (UID {uid} BODY[{section.Groups[1].Value}]<{offset}> {{{piece.Length}}}", piece + ")", $"{tag} OK done"];
    }

    private static readonly FakePart DefaultBody = FakePart.Text("hello", encoding: "7BIT");

    private static string FetchItems(FakeMail mail, string requested)
    {
        var items = new List<string> { $"UID {mail.Uid}" };
        if (requested.Contains("INTERNALDATE"))
        {
            var received = mail.ReceivedAt ?? new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
            items.Add($"INTERNALDATE \"{Date(received, "dd-MMM-yyyy HH:mm:ss zzz")}\"");
        }

        if (requested.Contains("FLAGS"))
        {
            var flags = new List<string>();
            if (mail.Seen)
            {
                flags.Add(@"\Seen");
            }

            if (mail.Deleted)
            {
                flags.Add(@"\Deleted");
            }

            items.Add($"FLAGS ({string.Join(' ', flags)})");
        }

        if (requested.Contains("X-GM-MSGID"))
        {
            items.Add($"X-GM-MSGID {mail.GmailId}");
        }

        if (requested.Contains("BODYSTRUCTURE"))
        {
            items.Add($"BODYSTRUCTURE {(mail.Body ?? DefaultBody).Structure()}");
        }

        var (subject, fromName) = (Raw(mail.Subject, mail.HeaderCharset), Raw(mail.FromName, mail.HeaderCharset));
        if (requested.Contains("ENVELOPE"))
        {
            var date = mail.SentAt is { } sent ? $"\"{Date(sent, "ddd, dd MMM yyyy HH:mm:ss zzz")}\"" : "NIL";
            var from = mail.FromAddress is null
                ? "NIL"
                : $"(({Quote(fromName)} NIL {Quote(mail.FromAddress.Split('@')[0])} {Quote(mail.FromAddress.Split('@')[1])}))";
            items.Add($"ENVELOPE ({date} {Quote(subject)} {from} NIL NIL NIL NIL NIL NIL {Quote(mail.MessageId)})");
        }

        // literal 要放最後：後面接的是關閉 FETCH 的括號
        if (HeaderFieldsPattern.Match(requested) is { Success: true } fields)
        {
            var headers = new StringBuilder();
            if (subject is not null) headers.Append($"Subject: {subject}\r\n");
            if (mail.FromAddress is not null) headers.Append(fromName is null ? $"From: {mail.FromAddress}\r\n" : $"From: {fromName} <{mail.FromAddress}>\r\n");
            headers.Append("\r\n");
            items.Add($"BODY[{fields.Groups[1].Value}] {{{headers.Length}}}\r\n{headers}");
        }

        return string.Join(' ', items);
    }

    private static readonly System.Text.RegularExpressions.Regex HeaderFieldsPattern = new(@"BODY\.PEEK\[(HEADER\.FIELDS \([^)]*\))\]");

    // 有 charset 時照那個編碼轉成原始 byte、不加 RFC 2047 的標記，和沒照標準寫的信一樣。Latin1 讓每個 byte 對到一個字
    private static string? Raw(string? value, string? charset) =>
        value is null || charset is null ? value : Encoding.Latin1.GetString(Encoding.GetEncoding(charset).GetBytes(value));

    // zzz 會輸出 +08:00，IMAP 要的是 +0800，只能改最後的偏移，不能動時間裡的冒號
    private static string Date(DateTimeOffset value, string format)
    {
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        return text[..^3] + text[^2..];
    }

    private static string Quote(string? value) =>
        value is null ? "NIL" : $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    private FakeFolder? Find(string wireName)
    {
        foreach (var folder in Snapshot())
        {
            if (Encode(folder.Name) == wireName)
            {
                return folder;
            }
        }

        return null;
    }

    private List<FakeFolder> Snapshot()
    {
        lock (_folders)
        {
            return [.. _folders];
        }
    }

    // 空白分隔，但引號和括號裡的空白不切開。引號會拿掉，括號保留
    private static List<string> Tokenize(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var (inQuote, depth) = (false, 0);
        foreach (var c in command)
        {
            if (c == '"')
            {
                inQuote = !inQuote;
                if (depth > 0)
                {
                    current.Append(c);
                }

                continue;
            }

            if (!inQuote && c == '(')
            {
                depth++;
            }

            if (!inQuote && c == ')')
            {
                depth--;
            }

            if (c == ' ' && !inQuote && depth == 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        tokens.Add(current.ToString());
        return tokens;
    }

    // IMAP 的資料夾名稱用 modified UTF-7，「專案」要變成 &Vqhs0A-
    private static string Encode(string name)
    {
        var result = new StringBuilder();
        var index = 0;
        while (index < name.Length)
        {
            if (name[index] is >= ' ' and <= '~')
            {
                result.Append(name[index] == '&' ? "&-" : name[index].ToString());
                index++;
                continue;
            }

            var end = index;
            while (end < name.Length && name[end] is < ' ' or > '~')
            {
                end++;
            }

            var base64 = Convert.ToBase64String(Encoding.BigEndianUnicode.GetBytes(name[index..end]));
            result.Append('&').Append(base64.TrimEnd('=').Replace('/', ',')).Append('-');
            index = end;
        }

        return result.ToString();
    }
}
