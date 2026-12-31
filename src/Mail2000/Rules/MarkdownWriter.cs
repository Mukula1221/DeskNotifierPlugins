using System.Text;

namespace DeskNotifier.Plugins.Mail2000.Rules;

[Flags]
internal enum TextStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
}

internal abstract record MdRun;

internal sealed record MdText(string Text, TextStyle Style) : MdRun;

internal sealed record MdLink(string Text, Uri Target) : MdRun;

/// <param name="Address">可以直接寫進 Markdown 的網址，沒有空白和括號。</param>
internal sealed record MdImage(string Alt, string Address) : MdRun;

internal sealed record MdBreak : MdRun;

internal abstract record MdBlock;

/// <param name="Level">0 是段落，1 到 6 是標題。</param>
internal sealed record MdParagraph(IReadOnlyList<MdRun> Runs, int Level) : MdBlock;

internal sealed record MdList(bool IsOrdered, int Start, IReadOnlyList<IReadOnlyList<MdBlock>> Items) : MdBlock;

internal sealed record MdQuote(IReadOnlyList<MdBlock> Blocks) : MdBlock;

internal sealed record MdCode(string Text) : MdBlock;

internal sealed record MdRule : MdBlock;

/// <summary>第一列是表頭。每一列的格數一樣。格子裡沒有 <see cref="MdBreak"/>。</summary>
internal sealed record MdTable(IReadOnlyList<IReadOnlyList<IReadOnlyList<MdRun>>> Rows) : MdBlock;

/// <summary>把 <see cref="HtmlToMarkdown"/> 整理好的區塊寫成 Markdown 和純文字。</summary>
internal static class MarkdownWriter
{
    // 原文裡的這些字元一律加 \，才不會被當成 Markdown 語法。CommonMark 允許任何 ASCII 標點前面加 \
    private static readonly HashSet<char> Special = ['\\', '`', '*', '_', '[', ']', '<', '>', '!', '|', '~', '&', '#', '+', '-', '='];

    /// <summary>寫成 Markdown，最多 <paramref name="maxLength"/> 字。放不下的區塊和後面的都不寫，回傳的 IsTruncated 是 true。</summary>
    public static (string Markdown, bool IsTruncated) Markdown(IReadOnlyList<MdBlock> blocks, int maxLength)
    {
        var text = new StringBuilder();
        foreach (var block in blocks)
        {
            var part = string.Join('\n', LinesOf(block));

            // 第一個區塊就超過時照樣寫，讓主程式截斷，總比沒有內文好
            if (text.Length > 0 && text.Length + 2 + part.Length > maxLength) return (text.ToString(), true);
            if (text.Length > 0) text.Append("\n\n");
            text.Append(part);
        }

        return (text.ToString(), false);
    }

    /// <summary>清單那一行和系統通知用的文字：沒有 Markdown 符號，連結只留文字。</summary>
    public static string PlainText(IReadOnlyList<MdBlock> blocks)
    {
        var lines = new List<string>();
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdParagraph p:
                    lines.Add(PlainText(p.Runs));
                    break;
                case MdList list:
                    lines.AddRange(list.Items.Select(PlainText));
                    break;
                case MdQuote quote:
                    lines.Add(PlainText(quote.Blocks));
                    break;
                case MdCode code:
                    lines.Add(code.Text);
                    break;
                case MdTable table:
                    lines.AddRange(table.Rows.Select(row => string.Join(' ', row.Select(PlainText).Where(cell => cell.Length > 0))));
                    break;
            }
        }

        return string.Join('\n', lines.Where(line => line.Length > 0));
    }

    private static string PlainText(IReadOnlyList<MdRun> runs) => string.Concat(runs.Select(run => run switch
    {
        MdText text => text.Text,
        MdLink link => link.Text,
        MdImage => "[圖片]",
        _ => "\n",
    }));

    private static List<string> Lines(IReadOnlyList<MdBlock> blocks)
    {
        var lines = new List<string>();
        foreach (var block in blocks)
        {
            if (lines.Count > 0) lines.Add("");
            lines.AddRange(LinesOf(block));
        }

        return lines;
    }

    private static IEnumerable<string> LinesOf(MdBlock block) => block switch
    {
        MdParagraph { Level: 0 } p => Inline(p.Runs).Split('\n'),
        MdParagraph p => [new string('#', p.Level) + " " + Inline([.. p.Runs.Select(r => r is MdBreak ? new MdText(" ", TextStyle.None) : r)])],
        MdList list => ListLines(list),
        MdQuote quote => Lines(quote.Blocks).Select(line => line.Length == 0 ? ">" : "> " + line),
        MdCode code => CodeLines(code.Text),
        MdRule => ["---"],
        MdTable table => TableLines(table),
        _ => [],
    };

    private static List<string> ListLines(MdList list)
    {
        var lines = new List<string>();
        for (var i = 0; i < list.Items.Count; i++)
        {
            // 第二行以後縮排到和項目文字對齊，才算同一個項目
            var marker = list.IsOrdered ? $"{list.Start + i}. " : "- ";
            var item = Lines(list.Items[i]);
            for (var j = 0; j < item.Count; j++)
            {
                lines.Add(j == 0 ? marker + item[j] : item[j].Length == 0 ? "" : new string(' ', marker.Length) + item[j]);
            }
        }

        return lines;
    }

    private static List<string> CodeLines(string text)
    {
        var longest = 0;
        var current = 0;
        foreach (var c in text)
        {
            current = c == '`' ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        // 圍欄要比內文最長的一串 ` 還長，內文才不會提早結束程式碼區塊
        var fence = new string('`', Math.Max(3, longest + 1));
        return [fence, .. text.Split('\n'), fence];
    }

    private static List<string> TableLines(MdTable table)
    {
        static string Row(IReadOnlyList<IReadOnlyList<MdRun>> cells) => "| " + string.Join(" | ", cells.Select(Inline)) + " |";

        var lines = new List<string> { Row(table.Rows[0]), "|" + string.Concat(Enumerable.Repeat(" --- |", table.Rows[0].Count)) };
        lines.AddRange(table.Rows.Skip(1).Select(Row));
        return lines;
    }

    private static string Inline(IReadOnlyList<MdRun> runs)
    {
        var output = new StringBuilder();
        var atLineStart = true;
        foreach (var run in Merged(runs))
        {
            switch (run)
            {
                case MdBreak:
                    output.Append('\n');
                    atLineStart = true;
                    break;
                case MdLink link:
                    output.Append('[').Append(Escape(link.Text, ref atLineStart)).Append("](").Append(Destination(link.Target)).Append(')');
                    atLineStart = false;
                    break;
                case MdImage image:
                    output.Append("![").Append(Escape(image.Alt, ref atLineStart)).Append("](").Append(image.Address).Append(')');
                    atLineStart = false;
                    break;
                case MdText text:
                    AppendStyled(output, text, ref atLineStart);
                    break;
            }
        }

        return output.ToString();
    }

    // 刪除線和粗體斜體同時有時只留刪除線，標記才不會疊在一起。
    // 相鄰而且中間沒有空白或標點的粗體、斜體併成一段，不然 **粗***斜* 這種寫法可能露出星號
    private static List<MdRun> Merged(IReadOnlyList<MdRun> runs)
    {
        var merged = new List<MdRun>();
        foreach (var run in runs)
        {
            if (run is not MdText text)
            {
                merged.Add(run);
                continue;
            }

            var style = text.Style.HasFlag(TextStyle.Strike) ? TextStyle.Strike : text.Style;
            if (merged.Count > 0 && merged[^1] is MdText last && (last.Style == style || Touching(last, style, text.Text)))
                merged[^1] = new MdText(last.Text + text.Text, last.Style | style);
            else
                merged.Add(new MdText(text.Text, style));
        }

        return merged;
    }

    private static bool Touching(MdText last, TextStyle style, string next) =>
        last.Style is not TextStyle.None and not TextStyle.Strike && style is not TextStyle.None and not TextStyle.Strike
        && !IsEdge(LastRune(last.Text)) && !IsEdge(FirstRune(next));

    // CommonMark 規定標記內側緊貼標點時，外側也要是空白或標點，不然標記會原樣顯示，例如 境**「好了」**。
    // 所以頭尾的空白和標點都放到標記外面
    private static void AppendStyled(StringBuilder output, MdText text, ref bool atLineStart)
    {
        var start = 0;
        foreach (var rune in text.Text.EnumerateRunes())
        {
            if (!IsEdge(rune)) break;
            start += rune.Utf16SequenceLength;
        }

        var end = text.Text.Length;
        while (end > start && Rune.DecodeLastFromUtf16(text.Text.AsSpan(0, end), out var rune, out var length) == System.Buffers.OperationStatus.Done && IsEdge(rune))
            end -= length;

        if (text.Style == TextStyle.None || start >= end)
        {
            output.Append(Escape(text.Text, ref atLineStart));
            return;
        }

        var marker = text.Style switch
        {
            TextStyle.Strike => "~~",
            TextStyle.Bold | TextStyle.Italic => "***",
            TextStyle.Bold => "**",
            _ => "*",
        };
        output.Append(Escape(text.Text[..start], ref atLineStart)).Append(marker);
        atLineStart = false;
        output.Append(Escape(text.Text[start..end], ref atLineStart)).Append(marker).Append(Escape(text.Text[end..], ref atLineStart));
    }

    private static string Escape(string text, ref bool atLineStart)
    {
        var output = new StringBuilder(text.Length + 8);
        var i = 0;

        // 行首的「1.」「2)」會變成編號清單
        if (atLineStart)
        {
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
            if (i > 0 && i < text.Length && text[i] is '.' or ')')
            {
                output.Append(text, 0, i).Append('\\').Append(text[i]);
                i++;
            }
            else
            {
                i = 0;
            }
        }

        for (; i < text.Length; i++)
        {
            if (Special.Contains(text[i])) output.Append('\\');
            output.Append(text[i]);
        }

        if (text.Length > 0) atLineStart = false;
        return output.ToString();
    }

    // 括號會提早結束網址。& 後面像 copy; 的會被當成 HTML entity 解碼，Markdig 在網址裡不理 \&，所以寫成 &amp;
    private static string Destination(Uri target) => target.AbsoluteUri
        .Replace(" ", "%20").Replace("<", "%3C").Replace(">", "%3E").Replace("(", "%28").Replace(")", "%29").Replace("&", "&amp;");

    private static bool IsEdge(Rune? rune) => rune is not { } r || Rune.IsWhiteSpace(r) || Rune.IsPunctuation(r) || Rune.IsSymbol(r);

    private static Rune? FirstRune(string text) => Rune.DecodeFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done ? rune : null;

    private static Rune? LastRune(string text) => Rune.DecodeLastFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done ? rune : null;
}
