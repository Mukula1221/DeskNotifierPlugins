using MimeKit.Text;

namespace DeskNotifier.Plugins.Mail2000.Rules;

internal abstract class HtmlNode;

internal sealed class HtmlText(string text) : HtmlNode
{
    public string Text => text;
}

internal sealed class HtmlElement(string name, IReadOnlyDictionary<string, string> attributes) : HtmlNode
{
    private static readonly HashSet<string> NotShown = ["head", "title", "script", "style", "template", "svg", "math", "iframe", "object", "embed"];

    public string Name => name;

    public List<HtmlNode> Children { get; } = [];

    /// <summary>瀏覽器不會顯示裡面的東西，例如 script 和隱藏的元素。</summary>
    public bool IsHidden { get; } = NotShown.Contains(name) || attributes.ContainsKey("hidden") || HidesItself(attributes.GetValueOrDefault("style"));

    public string? Attribute(string key) => attributes.GetValueOrDefault(key);

    // 電子報常用 display:none 藏預覽文字，Outlook 用 mso-hide:all
    private static bool HidesItself(string? style)
    {
        if (style is null) return false;
        var compact = string.Concat(style.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        return compact.Contains("display:none") || compact.Contains("visibility:hidden") || compact.Contains("mso-hide:all");
    }
}

/// <summary>
/// 把 HTML 讀成只有元素和文字的樹，給 <see cref="HtmlToMarkdown"/> 用。不連網，不跑 script。
/// 沒關的 <c>p</c>、<c>li</c>、<c>td</c> 照 HTML 的規則自動關，找不到開始標籤的結束標籤略過。
/// </summary>
internal static class HtmlTree
{
    private static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];

    // 這些開始標籤會關掉還沒關的 p
    private static readonly HashSet<string> ClosesParagraph =
    [
        "address", "article", "aside", "blockquote", "center", "div", "dl", "fieldset", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "hr", "main", "nav", "ol", "p", "pre", "section", "table", "ul",
    ];

    private static readonly HashSet<string> TableParts = ["table", "caption", "tbody", "thead", "tfoot", "tr", "td", "th"];

    // 找要關的元素時，遇到這些就停，不會關到表格或格子外面去
    private static readonly HashSet<string> Scope = ["#root", "html", "table", "td", "th", "caption", "template", "object"];
    private static readonly HashSet<string> TableScope = ["#root", "html", "table", "template"];
    private static readonly HashSet<string> ListScope = [.. Scope, "ul", "ol"];
    private static readonly HashSet<string> DefinitionScope = [.. Scope, "dl"];
    private static readonly HashSet<string> CellScope = ["#root", "html", "table", "template", "tr"];
    private static readonly HashSet<string> RowScope = ["#root", "html", "table", "template", "tbody", "thead", "tfoot"];

    /// <exception cref="FormatException">巢狀超過 <paramref name="maxDepth"/> 層。</exception>
    public static HtmlElement Parse(string html, int maxDepth)
    {
        var root = new HtmlElement("#root", new Dictionary<string, string>());
        var open = new List<HtmlElement> { root };
        using var reader = new StringReader(html);
        var tokenizer = new HtmlTokenizer(reader);
        while (tokenizer.ReadNextToken(out var token))
        {
            switch (token)
            {
                case HtmlDataToken data when token.Kind is HtmlTokenKind.Data or HtmlTokenKind.CData:
                    open[^1].Children.Add(new HtmlText(data.Data));
                    break;
                case HtmlTagToken { IsEndTag: true } tag:
                    End(open, tag.Name.ToLowerInvariant());
                    break;
                case HtmlTagToken tag:
                    Start(open, tag, maxDepth);
                    break;
            }
        }

        return root;
    }

    private static void Start(List<HtmlElement> open, HtmlTagToken tag, int maxDepth)
    {
        var name = tag.Name.ToLowerInvariant();
        CloseImplied(open, name);

        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in tag.Attributes) attributes.TryAdd(attribute.Name, attribute.Value ?? "");

        var element = new HtmlElement(name, attributes);
        open[^1].Children.Add(element);
        if (tag.IsEmptyElement || Void.Contains(name)) return;

        // open 的第一個是 root，不算一層
        if (open.Count > maxDepth) throw new FormatException("HTML 巢狀太深");
        open.Add(element);
    }

    private static void CloseImplied(List<HtmlElement> open, string name)
    {
        if (ClosesParagraph.Contains(name)) CloseNearest(open, ["p"], Scope);

        switch (name)
        {
            case "li":
                CloseNearest(open, ["li"], ListScope);
                break;
            case "dt" or "dd":
                CloseNearest(open, ["dt", "dd"], DefinitionScope);
                break;
            case "td" or "th":
                CloseNearest(open, ["td", "th"], CellScope);
                break;
            case "tr":
                CloseNearest(open, ["tr"], RowScope);
                break;
            case "tbody" or "thead" or "tfoot":
                CloseNearest(open, ["tbody", "thead", "tfoot"], TableScope);
                break;
        }
    }

    private static void End(List<HtmlElement> open, string name)
    {
        switch (name)
        {
            // 瀏覽器把 </br> 當成 <br>
            case "br":
                open[^1].Children.Add(new HtmlElement("br", new Dictionary<string, string>()));
                return;
            case "li":
                CloseNearest(open, ["li"], ListScope);
                return;
            default:
                CloseNearest(open, [name], TableParts.Contains(name) ? TableScope : Scope);
                return;
        }
    }

    private static void CloseNearest(List<HtmlElement> open, string[] names, HashSet<string> scope)
    {
        for (var i = open.Count - 1; i > 0; i--)
        {
            if (names.Contains(open[i].Name))
            {
                open.RemoveRange(i, open.Count - i);
                return;
            }

            if (scope.Contains(open[i].Name)) return;
        }
    }
}
