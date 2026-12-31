using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskNotifier.Plugins.Mail2000.Rules;

/// <param name="Markdown">閱讀畫面用的內文。</param>
/// <param name="PlainText">清單那一行和系統通知用的文字，沒有 Markdown 符號，連結只留文字。</param>
/// <param name="IsTruncated">內文太長，<see cref="Markdown"/> 只寫了前面幾個區塊。</param>
internal sealed record ConvertedHtml(string Markdown, string PlainText, bool IsTruncated);

/// <summary>要寫成 Markdown 圖片的一張圖。</summary>
/// <param name="Address">可以直接寫進 Markdown 的網址，沒有空白和括號。</param>
/// <param name="Name">HTML 沒有替代文字時用這個。</param>
internal sealed record HtmlImage(string Address, string Name);

/// <summary>
/// 把只有 HTML 的信轉成主程式看得懂的 Markdown：段落、標題、粗體、斜體、刪除線、清單、引言、程式碼、分隔線、表格和連結。
/// 不連網：圖片只留替代文字（呼叫的人可以決定哪些要留下網址），script、style 和隱藏的元素不輸出。只有 http 和 https 的連結保留網址。
/// </summary>
internal static partial class HtmlToMarkdown
{
    public const int MaxDepth = 256;

    // 主程式只留內文前 20,000 字（MessageContent 的說明）。插件先在區塊之間停，連結才不會被截成一半
    public const int MaxMarkdownLength = 20_000;

    // 主程式的表格上限。超過的話主程式顯示原文，所以當成排版用的表格攤平
    private const int MaxTableColumns = 20;
    private const int MaxTableRows = 200;

    private static readonly HashSet<string> BlockNames =
    [
        "address", "article", "aside", "body", "caption", "center", "dd", "details", "div", "dl", "dt", "fieldset", "figcaption", "figure",
        "footer", "form", "header", "html", "legend", "li", "main", "nav", "p", "section", "summary", "tbody", "td", "tfoot", "th", "thead", "tr",
    ];

    /// <param name="imageOf">從 <c>src</c> 決定圖片怎麼寫，回傳 null 就只留替代文字。沒給的話全部只留替代文字。</param>
    /// <exception cref="FormatException">巢狀超過 <see cref="MaxDepth"/> 層。</exception>
    public static ConvertedHtml Convert(string html, Func<string, HtmlImage?>? imageOf = null)
    {
        var blocks = new Builder(imageOf ?? (_ => null)).Build(HtmlTree.Parse(html, MaxDepth));
        var (markdown, isTruncated) = MarkdownWriter.Markdown(blocks, MaxMarkdownLength);
        return new ConvertedHtml(markdown, MarkdownWriter.PlainText(blocks), isTruncated);
    }

    // 連結文字開頭看起來是網址，網站卻和真正打開的不同時，回傳真正的網站。釣魚信常把連結文字寫成銀行的網址
    // 網站用 punycode，長得很像的假網域才看得出來。開頭的 www. 拿掉，主程式才不會把它也變成連結
    private static string? OtherSite(string text, Uri target)
    {
        var first = text.Split(' ')[0];
        var written = first.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || first.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? first
            : AddressLike().IsMatch(first) ? "https://" + first : null;
        if (written is null || Parse(written) is not { Host.Length: > 0 } shown) return null;

        var real = WithoutWww(target.IdnHost);

        // 寫在文字裡的主機轉不了，就一定不是真正打開的那個
        if (AsciiHost(shown) is not { } shownHost) return real;
        var site = WithoutWww(shownHost);
        return real == site || real.EndsWith("." + site, StringComparison.Ordinal) ? null : real;
    }

    private static string WithoutWww(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }

    // bank.example、www.bank.example/login 這種沒寫 https:// 的網址
    [GeneratedRegex(@"^[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}(?:[/:?#]\S*)?$")]
    private static partial Regex AddressLike();

    private static Uri? HttpTarget(string? href) =>
        Parse(href?.Trim()) is { } uri && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && AsciiHost(uri) is { Length: > 0 }
            ? uri
            : null;

    private static Uri? Parse(string? address)
    {
        try
        {
            return Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null;
        }
        catch (IndexOutOfRangeException)
        {
            // .NET 的 bug：// 後面接一個改變文字方向的字元會丟例外，不是回傳 false
            return null;
        }
    }

    // 連線真正用的主機。轉不成 xn-- 寫法的是 null：有的讀 IdnHost 才丟例外，有的不丟，但是外文字母原樣留著，看不出是假的
    private static string? AsciiHost(Uri uri)
    {
        try
        {
            return uri.IdnHost is var host && host.All(char.IsAscii) ? host : null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    // HTML 的空白，加上 &nbsp;
    [GeneratedRegex(@"[ \t\n\r\f ]+")]
    private static partial Regex Whitespace();

    // 和主程式純文字的規則一樣：遇到空白、<>"' 或全形標點就結束，前面緊接英文字母或數字的不算
    [GeneratedRegex(@"(?<![A-Za-z0-9])https?://[^\s<>""'，。、；：！？「」（）]+", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrl();

    private sealed record Cell(IReadOnlyList<MdBlock> Blocks, int Span, bool HasTable);

    private sealed class Builder(Func<string, HtmlImage?> imageOf)
    {
        // 閱讀畫面的清單和引言最多畫 8 層，更深的畫在第 8 層，轉換也停在 8 層
        // 每多一層，裡面每一行都要多加縮排或 >，故意做很深的信會讓 Markdown 變成原信的上百倍
        private const int MaxContainers = 8;

        // 外面包了幾層清單和引言
        private int _containers;

        private List<MdBlock> _blocks = [];
        private List<MdRun> _runs = [];
        private TextStyle _style;
        private int _level;

        // 在 <a> 裡面時，文字先收在 _linkText，連結結束或換段落時才變成一個 MdLink
        private Uri? _link;
        private readonly StringBuilder _linkText = new();

        public List<MdBlock> Build(HtmlElement root)
        {
            Walk(root);
            EndParagraph();
            return _blocks;
        }

        private void Walk(HtmlNode node)
        {
            if (node is HtmlText text)
            {
                AddText(text.Text);
                return;
            }

            var element = (HtmlElement)node;
            if (element.IsHidden) return;

            switch (element.Name)
            {
                case "br":
                    AddBreak();
                    break;
                case "img":
                    Image(element);
                    break;
                case "a":
                    Link(element);
                    break;
                case "b" or "strong":
                    Styled(element, TextStyle.Bold);
                    break;
                case "i" or "em" or "cite" or "dfn" or "var":
                    Styled(element, TextStyle.Italic);
                    break;
                case "s" or "strike" or "del":
                    Styled(element, TextStyle.Strike);
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    Heading(element, element.Name[1] - '0');
                    break;
                case "ul" or "ol":
                    List(element);
                    break;
                case "blockquote" when _containers >= MaxContainers:
                    EndParagraph();
                    WalkChildren(element);
                    EndParagraph();
                    break;
                case "blockquote":
                    EndParagraph();
                    if (Contained(() => WalkChildren(element)) is { Count: > 0 } quoted) _blocks.Add(new MdQuote(quoted));
                    break;
                case "pre":
                    Code(element);
                    break;
                case "hr":
                    EndParagraph();
                    _blocks.Add(new MdRule());
                    break;
                case "table":
                    Table(element);
                    break;
                default:
                    var isBlock = BlockNames.Contains(element.Name);
                    if (isBlock) EndParagraph();
                    WalkChildren(element);
                    if (isBlock) EndParagraph();
                    break;
            }
        }

        private void WalkChildren(HtmlElement element)
        {
            foreach (var child in element.Children) Walk(child);
        }

        private void Image(HtmlElement element)
        {
            var alt = element.Attribute("alt") ?? "";
            if (element.Attribute("src") is not { Length: > 0 } source || imageOf(source) is not { } image)
            {
                AddText(alt);
                return;
            }

            // 縮圖外面的連結連到原圖。圖片自己就可以按，連結裡其他的文字照樣是連結
            EndLink();
            _runs.Add(new MdImage(string.IsNullOrWhiteSpace(alt) ? image.Name : Whitespace().Replace(alt, " ").Trim(), image.Address));
        }

        private void AddText(string text)
        {
            if (_link is not null) _linkText.Append(text);
            else _runs.Add(new MdText(text, _style));
        }

        private void AddBreak()
        {
            if (_link is not null) _linkText.Append(' ');
            else _runs.Add(new MdBreak());
        }

        private void Styled(HtmlElement element, TextStyle style)
        {
            var outer = _style;
            _style |= style;
            WalkChildren(element);
            _style = outer;
        }

        private void Link(HtmlElement element)
        {
            // 連結裡面的連結只留文字
            if (_link is not null || HttpTarget(element.Attribute("href")) is not { } target)
            {
                WalkChildren(element);
                return;
            }

            _link = target;
            WalkChildren(element);
            EndLink();
            _link = null;
        }

        // 沒有文字的連結不輸出，例如只有一張沒有替代文字的圖片
        private void EndLink()
        {
            if (_link is null) return;
            var text = Whitespace().Replace(_linkText.ToString(), " ").Trim();
            _linkText.Clear();
            if (text.Length == 0) return;

            _runs.Add(new MdLink(text, _link));
            if (OtherSite(text, _link) is { } site) _runs.Add(new MdText($"（{site}）", TextStyle.None));
        }

        private void Heading(HtmlElement element, int level)
        {
            EndParagraph();
            var outer = _level;
            _level = level;
            WalkChildren(element);
            EndParagraph();
            _level = outer;
        }

        private void List(HtmlElement element)
        {
            EndParagraph();
            if (_containers >= MaxContainers)
            {
                WalkChildren(element);
                EndParagraph();
                return;
            }

            var items = new List<List<MdBlock>>();
            foreach (var child in element.Children)
            {
                var blocks = Contained(() => Walk(child));
                if (blocks.Count == 0) continue;

                // 不在 <li> 裡的東西，例如直接放在 <ul> 裡的子清單，併進前一項
                if (child is HtmlElement { Name: "li" } || items.Count == 0) items.Add(blocks);
                else items[^1].AddRange(blocks);
            }

            if (items.Count == 0) return;
            var start = int.TryParse(element.Attribute("start"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 999_999_000 ? n : 1;
            _blocks.Add(new MdList(element.Name == "ol", start, items));
        }

        private void Code(HtmlElement element)
        {
            EndParagraph();
            var raw = new StringBuilder();
            RawText(element, raw);

            // 瀏覽器不顯示 <pre> 後面緊接的第一個換行
            var text = raw.ToString().ReplaceLineEndings("\n");
            if (text.StartsWith('\n')) text = text[1..];
            text = text.TrimEnd();
            if (text.Trim().Length > 0) _blocks.Add(new MdCode(text));
        }

        private static void RawText(HtmlElement element, StringBuilder raw)
        {
            foreach (var child in element.Children)
            {
                switch (child)
                {
                    case HtmlText text:
                        raw.Append(text.Text);
                        break;
                    case HtmlElement { IsHidden: true }:
                        break;
                    case HtmlElement { Name: "br" }:
                        raw.Append('\n');
                        break;
                    case HtmlElement { Name: "img" } image:
                        raw.Append(image.Attribute("alt"));
                        break;
                    case HtmlElement inner:
                        RawText(inner, raw);
                        break;
                }
            }
        }

        private void Table(HtmlElement element)
        {
            EndParagraph();
            var rows = new List<List<Cell>>();
            var outside = new List<MdBlock>();
            CollectRows(element, rows, outside);

            // 標題和不在格子裡的文字放在表格前面，跟瀏覽器一樣
            _blocks.AddRange(outside);
            if (AsTable(element, rows) is { } table)
            {
                _blocks.Add(table);
                return;
            }

            foreach (var cell in rows.SelectMany(row => row)) _blocks.AddRange(cell.Blocks);
        }

        private void CollectRows(HtmlElement parent, List<List<Cell>> rows, List<MdBlock> outside)
        {
            foreach (var child in parent.Children)
            {
                switch (child)
                {
                    case HtmlElement { IsHidden: true }:
                        break;
                    case HtmlElement { Name: "tr" } row:
                        rows.Add(Cells(row, outside));
                        break;
                    case HtmlElement { Name: "tbody" or "thead" or "tfoot" } part:
                        CollectRows(part, rows, outside);
                        break;
                    default:
                        outside.AddRange(Nested(() => Walk(child)));
                        break;
                }
            }
        }

        private List<Cell> Cells(HtmlElement row, List<MdBlock> outside)
        {
            var cells = new List<Cell>();
            foreach (var child in row.Children)
            {
                switch (child)
                {
                    case HtmlElement { IsHidden: true }:
                        break;
                    case HtmlElement { Name: "td" or "th" } cell:
                        var span = int.TryParse(cell.Attribute("colspan"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 1000) : 1;
                        cells.Add(new Cell(Nested(() => WalkChildren(cell)), span, HasTable(cell)));
                        break;
                    default:
                        outside.AddRange(Nested(() => Walk(child)));
                        break;
                }
            }

            return cells;
        }

        private static bool HasTable(HtmlElement element) =>
            element.Children.OfType<HtmlElement>().Any(child => !child.IsHidden && (child.Name == "table" || HasTable(child)));

        // 資料表才畫成表格。電子報常用表格排版，那種攤平成一段一段比較好讀
        private static MdTable? AsTable(HtmlElement element, List<List<Cell>> rows)
        {
            if (element.Attribute("role")?.Trim().ToLowerInvariant() is "presentation" or "none") return null;

            var kept = rows.Where(row => row.Any(cell => cell.Blocks.Count > 0)).ToList();
            if (kept.Count < 2 || kept.Count > MaxTableRows) return null;
            if (kept.Any(row => row.Any(cell => cell.HasTable || cell.Blocks.Count > 1 || (cell.Blocks.Count == 1 && cell.Blocks[0] is not MdParagraph)))) return null;

            var columns = kept.Max(row => row.Sum(cell => cell.Span));
            if (columns < 2 || columns > MaxTableColumns) return null;

            var table = new List<IReadOnlyList<IReadOnlyList<MdRun>>>();
            foreach (var row in kept)
            {
                // Markdown 的表格格子裡不能換行，換成空白
                var cells = new List<IReadOnlyList<MdRun>>();
                foreach (var cell in row)
                {
                    cells.Add(cell.Blocks is [MdParagraph p] ? [.. p.Runs.Select(r => r is MdBreak ? new MdText(" ", TextStyle.None) : r)] : []);
                    for (var i = 1; i < cell.Span; i++) cells.Add([]);
                }

                while (cells.Count < columns) cells.Add([]);
                table.Add(cells);
            }

            return new MdTable(table);
        }

        // 清單項目和引言的內容，外面多包一層
        private List<MdBlock> Contained(Action walk)
        {
            _containers++;
            try
            {
                return Nested(walk);
            }
            finally
            {
                _containers--;
            }
        }

        // 清單項目、引言、表格的格子各自收成一組區塊。連結和粗體斜體照樣延續到裡面
        private List<MdBlock> Nested(Action walk)
        {
            var (blocks, runs, level) = (_blocks, _runs, _level);
            (_blocks, _runs, _level) = ([], [], 0);
            walk();
            EndParagraph();
            var nested = _blocks;
            (_blocks, _runs, _level) = (blocks, runs, level);
            return nested;
        }

        private void EndParagraph()
        {
            EndLink();
            var runs = _runs;
            _runs = [];
            foreach (var paragraph in Paragraphs(runs)) _blocks.Add(new MdParagraph(paragraph, _level));
        }

        // 照瀏覽器的方式合併空白，連續兩個以上的 <br> 當成分段，文字裡的網址變成連結
        private static List<List<MdRun>> Paragraphs(List<MdRun> runs)
        {
            var paragraphs = new List<List<MdRun>>();
            var current = new List<MdRun>();
            var breaks = 0;

            void Finish()
            {
                TrimEnd(current);
                if (current.Count > 0) paragraphs.Add(WithLinks(current));
                current = [];
            }

            void ApplyBreaks()
            {
                if (breaks == 1) current.Add(new MdBreak());
                else if (breaks > 1) Finish();
                breaks = 0;
            }

            foreach (var run in Joined(runs))
            {
                switch (run)
                {
                    case MdBreak:
                        if (current.Count == 0) continue;
                        TrimEnd(current);
                        breaks++;
                        break;
                    case MdText text:
                        var collapsed = Whitespace().Replace(text.Text, " ");
                        if (breaks > 0 || current.Count == 0 || current[^1] is MdText { Text: [.., ' '] }) collapsed = collapsed.TrimStart();
                        if (collapsed.Length == 0) continue;
                        ApplyBreaks();
                        if (current.Count > 0 && current[^1] is MdText last && last.Style == text.Style)
                            current[^1] = last with { Text = last.Text + collapsed };
                        else
                            current.Add(new MdText(collapsed, text.Style));
                        break;
                    default:
                        ApplyBreaks();
                        current.Add(run);
                        break;
                }
            }

            Finish();
            return paragraphs;
        }

        // 樣式一樣的相鄰文字先接成一段。之後才一段一段接上去的話，故意切成幾萬段的信要接好幾秒
        private static IEnumerable<MdRun> Joined(List<MdRun> runs)
        {
            var text = new StringBuilder();
            var style = TextStyle.None;
            foreach (var run in runs)
            {
                if (text.Length > 0 && (run is not MdText || ((MdText)run).Style != style))
                {
                    yield return new MdText(text.ToString(), style);
                    text.Clear();
                }

                if (run is MdText next)
                {
                    text.Append(next.Text);
                    style = next.Style;
                }
                else
                {
                    yield return run;
                }
            }

            if (text.Length > 0) yield return new MdText(text.ToString(), style);
        }

        private static void TrimEnd(List<MdRun> runs)
        {
            while (runs.Count > 0 && runs[^1] is MdText last)
            {
                var trimmed = last.Text.TrimEnd(' ');
                if (trimmed.Length > 0)
                {
                    runs[^1] = last with { Text = trimmed };
                    return;
                }

                runs.RemoveAt(runs.Count - 1);
            }
        }

        private static List<MdRun> WithLinks(List<MdRun> runs)
        {
            var result = new List<MdRun>();
            foreach (var run in runs)
            {
                if (run is not MdText text)
                {
                    result.Add(run);
                    continue;
                }

                var at = 0;
                foreach (Match match in BareUrl().Matches(text.Text))
                {
                    var url = TrimUrl(match.Value);
                    if (HttpTarget(url) is not { } target) continue;
                    if (match.Index > at) result.Add(text with { Text = text.Text[at..match.Index] });
                    result.Add(new MdLink(url, target));
                    at = match.Index + url.Length;
                }

                if (at < text.Text.Length) result.Add(text with { Text = text.Text[at..] });
            }

            return result;
        }

        // 結尾的標點和沒有成對的右括號不算進網址，例如「（見 https://a.example/x）。」
        private static string TrimUrl(string url)
        {
            // 每一種右括號多出來幾個。只數一次，往回退的時候跟著扣：每退一個字都重數的話，一長串右括號要好幾分鐘
            var text = url.AsSpan();
            Span<int> unpaired = [text.Count(')') - text.Count('('), text.Count(']') - text.Count('['), text.Count('}') - text.Count('{')];
            var end = url.Length;
            while (end > 0)
            {
                var closing = ")]}".IndexOf(url[end - 1]);
                if (closing >= 0 && unpaired[closing] > 0) unpaired[closing]--;
                else if (!".,;:!?".Contains(url[end - 1])) break;
                end--;
            }

            return url[..end];
        }
    }
}
