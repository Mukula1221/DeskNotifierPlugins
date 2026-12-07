using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace DeskNotifier.Plugins.Mail2000.Tests;

internal sealed record FakeMail(
    uint Uid,
    string? Subject = "hello",
    string? FromName = "Amy",
    string? FromAddress = "amy@example.com",
    string? MessageId = null,
    DateTimeOffset? SentAt = null,
    DateTimeOffset? ReceivedAt = null,
    bool Seen = false,
    bool Deleted = false);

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

    // 真的主機不保證先列上層資料夾
    public bool ListsInReverse { get; set; }

    // 收到以這串開頭的指令後就不再回應，模擬指令執行到一半主機當掉
    public string? GoSilentOn { get; set; }

    // 模擬 VPN 斷掉：連線還在，但主機不再回應
    public bool IsSilent { get; set; }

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

    public void Dispose() => _listener.Stop();

    private async Task ServeAsync()
    {
        using var tcp = await _listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(tcp.GetStream());
        await tls.AuthenticateAsServerAsync(TestCertificate.Create());
        using var reader = new StreamReader(tls, Encoding.ASCII);
        await using var writer = new StreamWriter(tls, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync("* OK [CAPABILITY IMAP4rev1 AUTH=LOGIN LITERAL+ NAMESPACE SPECIAL-USE] ready");
        while (await reader.ReadLineAsync() is { } line)
        {
            var (tag, command) = (line.Split(' ')[0], line[(line.IndexOf(' ') + 1)..]);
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

            foreach (var reply in await ReplyAsync(tag, command, reader, writer))
            {
                await writer.WriteLineAsync(reply);
            }
        }
    }

    private async Task<string[]> ReplyAsync(string tag, string command, StreamReader reader, StreamWriter writer)
    {
        if (command.StartsWith("AUTHENTICATE "))
        {
            await writer.WriteLineAsync("+ VXNlcm5hbWU6");
            await reader.ReadLineAsync();
            await writer.WriteLineAsync("+ UGFzc3dvcmQ6");
            var password = Encoding.ASCII.GetString(Convert.FromBase64String(await reader.ReadLineAsync() ?? ""));
            return [password == Password ? $"{tag} OK done" : $"{tag} NO refused"];
        }

        var words = Tokenize(command);
        return words[0] switch
        {
            "LOGIN" => [command.Contains(Password) ? $"{tag} OK done" : $"{tag} NO refused"],
            "CAPABILITY" => ["* CAPABILITY IMAP4rev1 AUTH=LOGIN LITERAL+ NAMESPACE SPECIAL-USE", $"{tag} OK done"],
            "NAMESPACE" => [$"* NAMESPACE ((\"{NamespacePrefix}\" \"{Separator}\")) NIL {SharedNamespace()}", $"{tag} OK done"],
            "LIST" => [.. List(words), $"{tag} OK done"],
            "STATUS" => Status(tag, words),
            "EXAMINE" or "SELECT" => Select(tag, words),
            "CLOSE" => [$"{tag} OK done"],
            "UID" when words[1] == "FETCH" && _selected is { FetchRefused: true } => [$"{tag} NO fetch refused"],
            "UID" when words[1] == "FETCH" =>[.. Fetch(words), $"{tag} OK done"],
            "LOGOUT" => ["* BYE closing", $"{tag} OK done"],
            _ => [$"{tag} OK done"],
        };
    }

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
        return
        [
            """* FLAGS (\Seen \Deleted)""", $"* {folder.Mails.Count} EXISTS", $"* OK [UIDVALIDITY {folder.UidValidity}] ok",
            $"* OK [UIDNEXT {folder.EffectiveUidNext}] ok",
            $"{tag} OK [{(words[0] == "EXAMINE" ? "READ-ONLY" : "READ-WRITE")}] done",
        ];
    }

    // 和真的主機一樣：「N:*」的範圍包含最後一封信，就算它的 UID 比 N 小
    private IEnumerable<string> Fetch(List<string> words)
    {
        var mails = _selected?.Mails.OrderBy(m => m.Uid).ToList() ?? [];
        var maxUid = mails.Count == 0 ? 0 : mails[^1].Uid;
        var ranges = words[2].Split(',').Select(part =>
        {
            var ends = part.Split(':').Select(e => e == "*" ? maxUid : uint.Parse(e)).ToArray();
            return (Low: ends.Min(), High: ends.Max());
        }).ToList();

        for (var index = 0; index < mails.Count; index++)
        {
            var mail = mails[index];
            if (ranges.Any(r => mail.Uid >= r.Low && mail.Uid <= r.High))
            {
                yield return $"* {index + 1} FETCH ({FetchItems(mail, words[3])})";
            }
        }
    }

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

        if (requested.Contains("ENVELOPE"))
        {
            var date = mail.SentAt is { } sent ? $"\"{Date(sent, "ddd, dd MMM yyyy HH:mm:ss zzz")}\"" : "NIL";
            var from = mail.FromAddress is null
                ? "NIL"
                : $"(({Quote(mail.FromName)} NIL {Quote(mail.FromAddress.Split('@')[0])} {Quote(mail.FromAddress.Split('@')[1])}))";
            items.Add($"ENVELOPE ({date} {Quote(mail.Subject)} {from} NIL NIL NIL NIL NIL NIL {Quote(mail.MessageId)})");
        }

        return string.Join(' ', items);
    }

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
