using System.Text;
using System.Text.RegularExpressions;
using DeskNotifier.Plugins.Mattermost.Api;

namespace DeskNotifier.Plugins.Mattermost.Rules;

/// <summary>
/// 照 Mattermost 11.9.1 伺服器的規則判斷一段文字有沒有提到自己。
/// 規則出處和例子見 docs/mattermost-server-notes.md 第 1 題。
/// 只看傳進來的文字：私訊、靜音、討論串、成員數上限、頻道層級的忽略設定，都由呼叫端處理。
/// </summary>
internal static class MentionDetector
{
    private static readonly string[] ChannelWideKeywords = ["@channel", "@all", "@here"];

    // 自動連結的文字不會被走訪：server/public/shared/markdown/autolink.go、inlines.go
    // 不用 \b：.NET 把中文字也算成字母，「請看https://」的「看」和「h」中間不算字的邊界
    private static readonly Regex AutoLink = new(
        @"(?<![A-Za-z0-9])(?:(?:https?|ftp)://|(?:mailto|tel):|www\.)\S*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // [文字](網址 "標題")：網址和標題不比對，顯示的文字要比對（notification_test.go:1235）
    // 用 NonBacktracking：整合程式的卡片可以有 80 萬個字，一長串 [ 用一般的比對方式要好幾分鐘
    private static readonly Regex InlineLink = new(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.NonBacktracking);

    public static bool MentionsMe(string message, Me me, bool channelWideAllowed)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;

        var keywords = BuildKeywords(me, channelWideAllowed);
        if (keywords.Count == 0) return false;
        var nonAsciiKeywords = keywords.Where(k => k.Any(c => c > 127)).ToList();
        var longest = keywords.Max(k => k.Length);

        foreach (var segment in ExtractTextSegments(message))
        foreach (var word in SplitWords(segment))
        {
            if (WordMentions(word, keywords, nonAsciiKeywords, longest)) return true;
        }
        return false;
    }

    // server/channels/app/mention_keywords.go:50-87
    private static HashSet<string> BuildKeywords(Me me, bool channelWideAllowed)
    {
        // 區分大小寫的集合：一般關鍵字存小寫，first_name 存原樣，比對方式見 Matches
        var keywords = new HashSet<string>(StringComparer.Ordinal);
        if (me.Username.Length > 0) keywords.Add("@" + me.Username.ToLowerInvariant());

        foreach (var key in me.Mentions.Keys)
        {
            var trimmed = key.Trim();
            if (trimmed.Length > 0) keywords.Add(trimmed.ToLowerInvariant());
        }

        // 名字全小寫時訊息不分大小寫都算，有大寫時要完全相同（mention_keywords.go:66-69）
        if (me.Mentions.FirstNameCounts && me.FirstName.Length > 0) keywords.Add(me.FirstName);

        // @here 一律照算，不看使用者在線上還是離開（使用者決定，伺服器會看，mention_keywords.go）
        if (channelWideAllowed)
        {
            foreach (var keyword in ChannelWideKeywords) keywords.Add(keyword);
        }
        return keywords;
    }

    // server/channels/app/notification.go:1419-1473
    // 程式碼區塊、行內程式碼、連結網址的位置會把文字切斷，前後的字不會被接在一起。
    private static IEnumerable<string> ExtractTextSegments(string message)
    {
        var current = new StringBuilder();
        var lines = message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var fenceChar = '\0';
        var fenceLength = 0;
        var previousIsParagraph = false;

        foreach (var line in lines)
        {
            if (fenceLength > 0)
            {
                if (IsClosingFence(line, fenceChar, fenceLength)) fenceLength = 0;
                continue;
            }

            if (TryOpenFence(line, out fenceChar, out fenceLength))
            {
                foreach (var segment in FlushText(current)) yield return segment;
                previousIsParagraph = false;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                current.Append('\n');
                previousIsParagraph = false;
                continue;
            }

            // CommonMark：縮排區塊不能插在段落中間，上一行是一般文字時下一行縮排仍算文字
            if (IsIndentedCode(line) && !previousIsParagraph)
            {
                foreach (var segment in FlushText(current)) yield return segment;
                continue;
            }

            current.Append(line).Append('\n');
            previousIsParagraph = true;
        }

        foreach (var segment in FlushText(current)) yield return segment;
    }

    private static IEnumerable<string> FlushText(StringBuilder buffer)
    {
        var text = buffer.ToString();
        buffer.Clear();
        if (text.Length == 0) yield break;

        // 先去行內程式碼再處理連結，不然程式碼裡的 [](...) 會被當成連結
        text = RemoveInlineCode(text);
        text = InlineLink.Replace(text, " $1 ");
        text = AutoLink.Replace(text, " ");
        yield return text;
    }

    // markdown/blocks.go:131-147：三個以上的 ` 或 ~。反引號圍欄的同一行後面不能再有反引號
    private static bool TryOpenFence(string line, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;
        var indent = LeadingSpaces(line);
        if (indent > 3 || indent >= line.Length) return false;

        var ch = line[indent];
        if (ch != '`' && ch != '~') return false;

        var run = 0;
        while (indent + run < line.Length && line[indent + run] == ch) run++;
        if (run < 3) return false;
        if (ch == '`' && line.IndexOf('`', indent + run) >= 0) return false;

        fenceChar = ch;
        fenceLength = run;
        return true;
    }

    private static bool IsClosingFence(string line, char fenceChar, int fenceLength)
    {
        var indent = LeadingSpaces(line);
        if (indent > 3) return false;
        var rest = line[indent..];
        var run = 0;
        while (run < rest.Length && rest[run] == fenceChar) run++;
        return run >= fenceLength && string.IsNullOrWhiteSpace(rest[run..]);
    }

    private static bool IsIndentedCode(string line) => line.StartsWith("    ") || line.StartsWith('\t');

    private static int LeadingSpaces(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ') count++;
        return count;
    }

    // markdown/inlines.go:144：前後用同樣個數的 ` 包起來。沒有成對時當一般文字
    private static string RemoveInlineCode(string text)
    {
        if (!text.Contains('`')) return text;

        var result = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] != '`')
            {
                result.Append(text[i++]);
                continue;
            }

            var runLength = RunLength(text, i);
            var close = FindClosingRun(text, i + runLength, runLength);
            if (close < 0)
            {
                result.Append(text, i, runLength);
                i += runLength;
                continue;
            }

            result.Append(' ');
            i = close + runLength;
        }
        return result.ToString();
    }

    private static int RunLength(string text, int start)
    {
        var length = 0;
        while (start + length < text.Length && text[start + length] == '`') length++;
        return length;
    }

    private static int FindClosingRun(string text, int from, int runLength)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] != '`')
            {
                i++;
                continue;
            }
            var length = RunLength(text, i);
            if (length == runLength) return i;
            i += length;
        }
        return -1;
    }

    // mention_parser_standard.go:33-36：不是字母、數字、也不是 : . - _ @ 的字元都是分隔符號
    private static IEnumerable<string> SplitWords(string text)
    {
        var word = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            var isWordChar = Rune.IsLetter(rune) || Rune.IsNumber(rune)
                || rune.Value is ':' or '.' or '-' or '_' or '@';
            if (isWordChar)
            {
                word.Append(rune.ToString());
                continue;
            }
            if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }
        if (word.Length > 0) yield return word.ToString();
    }

    // mention_parser_standard.go:30-129。伺服器用全頻道成員的關鍵字比，插件只有自己的，差別見筆記
    private static bool WordMentions(string word, HashSet<string> keywords, List<string> nonAsciiKeywords, int longest)
    {
        // :smile: 這種當表情符號，跳過
        if (word.Length > 1 && word[0] == ':' && word[^1] == ':') return false;

        word = word.TrimStart(':', '.', '-', '_');
        if (word.Length == 0) return false;

        if (Matches(word, keywords)) return true;

        // 比最長的關鍵字還長就不可能一樣，不用比。後面接幾十萬個點的字，每退一個就複製一次會很慢
        for (var end = word.Length; end > 0 && word[end - 1] is '.' or '-' or ':' or '_';)
        {
            end--;
            if (end <= longest && Matches(word[..end], keywords)) return true;
        }

        var isSystemMention = ChannelWideKeywords.Contains(word, StringComparer.OrdinalIgnoreCase);
        // 別人的 @帳號只是不再切小段。Go 這裡沒有 continue，仍要做下面的非 ASCII 比對
        if ((isSystemMention || !word.StartsWith('@')) && word.IndexOfAny(['.', '-', ':']) >= 0)
        {
            foreach (var piece in word.Split(['.', '-', ':'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (Matches(piece, keywords)) return true;
            }
        }

        // 中文、日文沒有空白分字：含非 ASCII 的關鍵字只要字裡包含就算，比對時不轉小寫
        return nonAsciiKeywords.Any(k => word.Contains(k, StringComparison.Ordinal));
    }

    private static bool Matches(string word, HashSet<string> keywords) =>
        word.Length > 0 && (keywords.Contains(word.ToLowerInvariant()) || keywords.Contains(word));
}
