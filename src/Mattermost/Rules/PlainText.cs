using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskNotifier.Plugins.Mattermost.Rules;

/// <summary>
/// 把 Mattermost 的 Markdown 轉成系統通知和清單那一行用的純文字：拿掉符號、留下文字，表情代碼換成 emoji。
/// 閱讀畫面不用這個，閱讀畫面照 Markdown 排版。
/// </summary>
internal static partial class PlainText
{
    // 程式碼和跳脫字元先換成這兩個字中間夾編號，其他規則才不會改到裡面的符號，最後再換回來
    private const char HoldStart = '';
    private const char HoldEnd = '';

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Emoji = new(LoadEmoji);

    public static string FromMarkdown(string markdown)
    {
        var lines = new List<string>();
        var inFence = false;
        foreach (var raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Fence().IsMatch(raw))
            {
                inFence = !inFence;
                continue;
            }

            var line = inFence ? raw.Trim() : Line(raw);
            if (line.Length > 0) lines.Add(line);
        }

        return string.Join('\n', lines);
    }

    private static string Line(string raw)
    {
        if (Rule().IsMatch(raw) || TableDivider().IsMatch(raw)) return "";

        var line = Heading().Replace(raw, "");
        line = Quote().Replace(line, "");
        line = Bullet().Replace(line, "- ");
        if (line.TrimStart().StartsWith('|'))
        {
            line = string.Join(" | ", line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()));
        }

        return Inline(line).Trim();
    }

    private static string Inline(string text)
    {
        var held = new List<string>();
        string Hold(string value)
        {
            held.Add(value);
            return $"{HoldStart}{held.Count - 1}{HoldEnd}";
        }

        text = CodeSpan().Replace(text, m => Hold(m.Groups[1].Value));
        text = Escaped().Replace(text, m => Hold(m.Groups[1].Value));
        text = Link().Replace(text, "$1");
        text = AutoLink().Replace(text, "$1");
        text = Bold().Replace(text, "$2");
        text = Strike().Replace(text, "$1");
        text = StarItalic().Replace(text, "$1");
        text = UnderscoreItalic().Replace(text, "$1");
        text = EmojiName().Replace(text, m => Emoji.Value.TryGetValue(m.Groups[1].Value, out var emoji) ? emoji : m.Value);
        return Held().Replace(text, m => held[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]);
    }

    // emoji.tsv 每一行是「名稱<Tab>碼點」，碼點之間用 - 隔開。# 開頭的是說明和授權
    private static IReadOnlyDictionary<string, string> LoadEmoji()
    {
        using var stream = typeof(PlainText).Assembly.GetManifestResourceStream("DeskNotifier.Plugins.Mattermost.emoji.tsv")
            ?? throw new InvalidOperationException("插件裡少了表情對照表 emoji.tsv");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            table[parts[0]] = string.Concat(parts[1].Split('-').Select(code => char.ConvertFromUtf32(int.Parse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
        }

        return table;
    }

    [GeneratedRegex(@"^\s*(```|~~~)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^\s*([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$")]
    private static partial Regex TableDivider();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*(>\s?)+")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^\s*[*+]\s+")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!~>|:])")]
    private static partial Regex Escaped();

    // 圖片 ![替代文字](網址) 和連結 [文字](網址) 都只留中括號裡的字
    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)\s]*(?:\s+""[^""]*"")?\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"<(https?://[^>\s]+)>")]
    private static partial Regex AutoLink();

    [GeneratedRegex(@"(\*\*|__)(?!\s)(.+?)(?<!\s)\1")]
    private static partial Regex Bold();

    [GeneratedRegex(@"~~(?!\s)(.+?)(?<!\s)~~")]
    private static partial Regex Strike();

    // 前後是英數字的不算，2*3*4 這種算式才不會被吃掉
    [GeneratedRegex(@"(?<![\w*])\*(?![\s*])(.+?)(?<![\s*])\*(?![\w*])")]
    private static partial Regex StarItalic();

    // 前後是英數字的不算，file_name_v2 這種名稱才不會被吃掉
    [GeneratedRegex(@"(?<![\w_])_(?![\s_])(.+?)(?<![\s_])_(?![\w_])")]
    private static partial Regex UnderscoreItalic();

    [GeneratedRegex(@":([a-z0-9_+\-]+):")]
    private static partial Regex EmojiName();

    [GeneratedRegex("(\\d+)")]
    private static partial Regex Held();
}
