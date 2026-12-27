using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskNotifier.Plugins;

internal static partial class TextTools
{
    /// <summary>系統通知第二行最多幾個字，超過的加「…」。和 Mail2000 插件一樣。</summary>
    public const int PreviewLength = 100;

    // 預覽只看開頭。別人可以貼幾百萬字的 log，全部整理一遍沒有意義
    private const int PreviewInput = 4000;

    /// <summary>接成一行，只留開頭。</summary>
    public static string Preview(string text)
    {
        var line = Spaces().Replace(text.Length > PreviewInput ? text[..PreviewInput] : text, " ").Trim();

        // 照使用者看到的字數算，emoji 這種兩個 char 的字不會被切一半
        var info = new StringInfo(line);
        return info.LengthInTextElements <= PreviewLength ? line : info.SubstringByTextElements(0, PreviewLength) + "…";
    }

    /// <summary>讓文字在 Markdown 裡照原樣顯示，並接成一行。</summary>
    public static string EscapeMarkdown(string text) => Special().Replace(Spaces().Replace(text, " ").Trim(), @"\$0");

    /// <summary>和 <see cref="EscapeMarkdown"/> 一樣，但是保留換行。</summary>
    public static string EscapeMarkdownLines(string text) => string.Join("  \n", text.ReplaceLineEndings("\n").Split('\n').Select(EscapeMarkdown));

    /// <summary>有沒有 <c>@帳號</c>。寫在程式碼裡的、網址裡的、別人比較長的帳號都不算。</summary>
    public static bool Mentions(string text, string account)
    {
        if (account.Length == 0) return false;

        var inFence = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart() is var start && (start.StartsWith("```", StringComparison.Ordinal) || start.StartsWith("~~~", StringComparison.Ordinal)))
            {
                inFence = !inFence;
                continue;
            }

            if (!inFence && MentionsInLine(CodeSpan().Replace(line, " "), account)) return true;
        }

        return false;
    }

    private static bool MentionsInLine(string line, string account)
    {
        for (var at = line.IndexOf('@'); at >= 0; at = line.IndexOf('@', at + 1))
        {
            var end = at + 1 + account.Length;
            if (string.Compare(line, at + 1, account, 0, account.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;

            // 前面是英數字的是 email，是斜線的是網址。中文後面直接接 @ 算
            var isStart = at == 0 || (!IsNameChar(line[at - 1]) && line[at - 1] != '/');
            var isEnd = end >= line.Length || (!IsNameChar(line[end]) && !(line[end] == '.' && end + 1 < line.Length && IsNameChar(line[end + 1])));
            if (isStart && isEnd) return true;
        }

        return false;
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\\`*_{}\[\]()#<>|~]")]
    private static partial Regex Special();

    [GeneratedRegex("`[^`]*`")]
    private static partial Regex CodeSpan();
}
