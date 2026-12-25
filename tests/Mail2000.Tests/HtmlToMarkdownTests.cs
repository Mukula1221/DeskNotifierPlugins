using System.Diagnostics;
using System.Text;
using DeskKit.Core.Text;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class HtmlToMarkdownTests
{
    // 轉出來的 Markdown 交給主程式的 MarkdownBlocks 解析，寫成一行字比對閱讀畫面上看到的東西
    private static string Shown(string html) => Describe(MarkdownBlocks.Parse(HtmlToMarkdown.Convert(html).Markdown));

    private static string Describe(IEnumerable<RichBlock> blocks) => string.Join(" ", blocks.Select(Describe));

    private static string Describe(RichBlock block) => block switch
    {
        RichParagraph p => $"P({Describe(p.Spans)})",
        RichHeading h => $"H({Describe(h.Spans)})",
        RichList { IsOrdered: true } list => $"OL{list.Start}[{string.Join("|", list.Items.Select(Describe))}]",
        RichList list => $"UL[{string.Join("|", list.Items.Select(Describe))}]",
        RichQuote q => $"Q[{Describe(q.Blocks)}]",
        RichCode c => $"CODE({c.Text})",
        RichRule => "HR",
        RichTable t => (t.HasHeader ? "T*" : "T") + string.Concat(t.Rows.Select(row => "[" + string.Concat(row.Select(cell => $"[{Describe(cell)}]")) + "]")),
        _ => block.GetType().Name,
    };

    private static string Describe(IEnumerable<RichSpan> spans)
    {
        var text = new StringBuilder();
        foreach (var span in spans)
        {
            text.Append(span switch
            {
                RichTextSpan s => Styled(s.Text, s.Style),
                RichLink link => $"<a href=\"{link.Target.OriginalString}\">{link.Text}</a>",
                RichLineBreak => "<br>",
                _ => span.GetType().Name,
            });
        }

        return text.ToString();
    }

    private static string Styled(string text, RichStyle style)
    {
        if (style.HasFlag(RichStyle.Strikethrough)) text = $"<s>{text}</s>";
        if (style.HasFlag(RichStyle.Italic)) text = $"<i>{text}</i>";
        if (style.HasFlag(RichStyle.Bold)) text = $"<b>{text}</b>";
        return text;
    }

    [Fact]
    public void Paragraphs_AreSeparatedByBlankLines()
    {
        Assert.Equal("甲\n\n乙\n\n丙", HtmlToMarkdown.Convert("<p>甲</p><div>乙</div>丙").Markdown);
        Assert.Equal("P(甲) P(乙) P(丙)", Shown("<div>甲<div>乙</div>丙</div>"));
    }

    [Fact]
    public void Whitespace_IsCollapsed() =>
        Assert.Equal("P(a b c d)", Shown("<p>  a\n  b&nbsp; c <span> d </span></p>"));

    [Fact]
    public void Emphasis_BecomesMarkdown()
    {
        Assert.Equal("這是**粗**、*斜*、~~刪~~和***都有***", HtmlToMarkdown.Convert("這是<b>粗</b>、<i>斜</i>、<s>刪</s>和<strong><em>都有</em></strong>").Markdown);
        Assert.Equal("P(a <b>b</b> <i>c</i>)", Shown("a<b> b </b><em> c</em>"));
    }

    [Fact]
    public void AdjacentStyles_DoNotShowMarkers()
    {
        var shown = Shown("<b>粗</b><i>斜</i>和<b><i>兩</i></b><b>粗</b>和<del>刪</del><b>粗</b>");
        Assert.DoesNotContain("*", shown);
        Assert.DoesNotContain("~", shown);
        Assert.Contains("<b>粗", shown);
        Assert.Contains("<s>刪</s>", shown);
    }

    [Fact]
    public void Bold_NextToChinesePunctuation_KeepsMarkersValid()
    {
        Assert.Equal("P(測試「<b>好了</b>」喔)", Shown("測試<b>「好了」</b>喔"));
        Assert.Equal("P(價格$<b>100</b>元，😀<b>笑</b>)", Shown("價格<b>$100</b>元，<b>😀笑</b>"));
        Assert.Equal("P(只有，標點)", Shown("只有<b>，</b>標點"));
    }

    [Fact]
    public void MarkdownCharacters_AreShownAsTyped()
    {
        const string text = "1. *a* _b_ #c |d| <e> [f](g) ~~h~~ `i` &amp; \\ !j";
        Assert.Equal($"P({text})", Shown("<p>1. *a* _b_ #c |d| &lt;e&gt; [f](g) ~~h~~ `i` &amp;amp; \\ !j</p>"));
        Assert.Equal("P(- 甲<br>> 乙<br># 丙<br>+ 丁<br>===<br>2) 戊<br>---)", Shown("<p>- 甲<br>&gt; 乙<br># 丙<br>+ 丁<br>===<br>2) 戊<br>---</p>"));
    }

    [Fact]
    public void Link_KeepsTextAndUrl()
    {
        var converted = HtmlToMarkdown.Convert("<p>請看<a href=\" https://a.example/x(1)?q=a b&amp;copy;=2 \">說明</a>。</p>");

        Assert.Equal("P(請看<a href=\"https://a.example/x%281%29?q=a%20b&copy;=2\">說明</a>。)", Shown("<p>請看<a href=\" https://a.example/x(1)?q=a b&amp;copy;=2 \">說明</a>。</p>"));
        Assert.Equal("請看說明。", converted.PlainText);
    }

    [Fact]
    public void Link_TextWithStylesAndImages_IsPlainText()
    {
        Assert.Equal("P(<a href=\"https://a.example/\">看更多 說明</a>)", Shown("<a href=\"https://a.example/\"><img src=\"x\" alt=\"看更多\"> <b>說明</b></a>"));
        Assert.Equal("P(甲)", Shown("<p>甲<a href=\"https://a.example/\"><img src=\"x\"></a></p>"));
    }

    [Fact]
    public void NonHttpLink_IsText() =>
        Assert.Equal("P(寄信 按我 回頂端 相對)",
            Shown("<a href=\"mailto:a@b.example\">寄信</a> <a href=\"javascript:alert(1)\">按我</a> <a href=\"#top\">回頂端</a> <a href=\"/x\">相對</a>"));

    [Fact]
    public void BareUrl_AfterChinese_BecomesLink()
    {
        Assert.Equal("P(請至<a href=\"https://a.example/f?x=1\">https://a.example/f?x=1</a>。謝謝)", Shown("<p>請至https://a.example/f?x=1。謝謝</p>"));
        Assert.Equal("P(看 (<a href=\"https://a.example/a_b\">https://a.example/a_b</a>).)", Shown("看 (https://a.example/a_b)."));
        Assert.Equal("P(<b>粗</b><a href=\"http://a.example/\">http://a.example/</a>)", Shown("<b>粗http://a.example/</b>"));
    }

    [Fact]
    public void Image_LeavesAltTextOnly()
    {
        var converted = HtmlToMarkdown.Convert("<p>前<img src=\"https://tracker.example/p.gif\" alt=\"公司標誌\">後</p>");

        Assert.Equal("前公司標誌後", converted.Markdown);
        Assert.DoesNotContain("tracker", converted.PlainText);
    }

    [Fact]
    public void ScriptsStylesAndHiddenElements_AreDropped() =>
        Assert.Equal("P(看得到)", Shown("""
            <html><head><title>標題</title><style>p { color: red }</style></head><body>
            <script>document.write('<p>寫出來</p>')</script><p hidden>藏1</p><div style="DISPLAY: none">藏2</div>
            <span style="mso-hide:all">藏3</span><p style="color:red; visibility : hidden">藏4</p><template>藏5</template>
            <p>看得到</p></body></html>
            """));

    [Fact]
    public void LineBreaks_OneBreaksTheLine_TwoStartANewParagraph() =>
        Assert.Equal("P(甲<br>乙) P(丙)", Shown("<p><br>甲 <br> 乙<br><br>丙<br></p>"));

    [Fact]
    public void PlainText_HasTheTextWithoutSymbols() =>
        Assert.Equal("標題\n請看說明，好\n- 不是清單\n甲\n乙", HtmlToMarkdown.Convert(
            "<h1>標題</h1><p>請看<a href=\"https://a.example/\">說明</a>，<b>好</b></p><p>- 不是清單</p><ul><li>甲</li><li>乙</li></ul>").PlainText);

    [Fact]
    public void ListsAndQuotes_StopAtEightLevels_LikeTheReadingView()
    {
        Assert.Equal(
            string.Concat(Enumerable.Repeat("Q[", 8)) + "P(深)" + new string(']', 8),
            Shown(string.Concat(Enumerable.Repeat("<blockquote>", 12)) + "深"));
        Assert.Equal(
            string.Concat(Enumerable.Repeat("UL[", 8)) + "P(深)|P(淺)" + new string(']', 8),
            Shown(string.Concat(Enumerable.Repeat("<ul><li>", 12)) + "深" + string.Concat(Enumerable.Repeat("</li></ul>", 4)) + "<li>淺"));
    }

    // 每多一層，裡面每一行都要多加縮排或 >。故意做的深層引言不能讓 Markdown 比原信大很多
    [Fact]
    public void DeepQuotes_DoNotBlowUpTheMarkdown()
    {
        var html = new StringBuilder(string.Concat(Enumerable.Repeat("<blockquote>", 250)));
        while (html.Length < 262_144) html.Append("a<br>");

        Assert.InRange(HtmlToMarkdown.Convert(html.ToString()).Markdown.Length, 1, 10 * html.Length);
    }

    // 釣魚信常把連結文字寫成銀行的網址，實際連到別的網站
    [Theory]
    [InlineData("https://evil.example/login", "https://www.bank.example/login", "evil.example")]
    [InlineData("https://evil.example/", "www.bank.example", "evil.example")]
    [InlineData("https://evil.example/", "bank.example/login", "evil.example")]
    [InlineData("https://www.bank.example.evil.example/", "https://www.bank.example/", "bank.example.evil.example")]
    [InlineData("https://evil.example/", "https://www.bank.example 登入", "evil.example")]
    public void LinkTextShowingAnotherSite_AddsTheRealSite(string target, string text, string site)
    {
        var html = $"<p>請登入<a href=\"{target}\">{text}</a>確認</p>";

        Assert.Equal($"P(請登入<a href=\"{target}\">{text}</a>（{site}）確認)", Shown(html));
        Assert.Equal($"請登入{text}（{site}）確認", HtmlToMarkdown.Convert(html).PlainText);
    }

    [Theory]
    [InlineData("https://www.shop.example/", "shop.example")]
    [InlineData("https://tracking.news.shop.example/c/1", "www.shop.example")]
    [InlineData("https://shop.example/a", "https://shop.example/b")]
    [InlineData("https://t.example/c", "立即逛逛")]
    [InlineData("https://t.example/c", "第 2.5 版")]
    public void LinkTextOfTheSameSite_StaysAsItIs(string target, string text) =>
        Assert.Equal($"P(<a href=\"{target}\">{text}</a>)", Shown($"<a href=\"{target}\">{text}</a>"));

    // 長得很像的假網域，用 punycode 寫出來才看得出不一樣
    [Fact]
    public void LookAlikeSite_ShowsPunycode() =>
        Assert.EndsWith("（xn--pple-43d.example）)", Shown("<a href=\"https://аpple.example/\">apple.example</a>"));

    // 寄一封信就能讓插件停掉：.NET 的 Uri 讀這幾種網址會丟例外，不是回傳 false
    [Theory]
    [InlineData("//&#x202E;")]
    [InlineData("//&#x200E;")]
    [InlineData("\\\\&#x200F;")]
    [InlineData("/\\&#x2066;")]
    public void LinksThatBreakUri_AreText(string target) => Assert.Equal("P(請看說明)", Shown($"請看<a href=\"{target}\">說明</a>"));

    // 主機名稱轉不成 xn-- 的寫法，看不出真正會打開哪裡
    [Theory]
    [InlineData("https://ü-.example/")]
    [InlineData("https://-a.аpple.example/")]
    public void LinksToHostsThatCannotBeConverted_AreText(string target) => Assert.Equal("P(請看說明)", Shown($"請看<a href=\"{target}\">說明</a>"));

    [Theory]
    [InlineData("https://ü-.example")]
    [InlineData("https://-a.аpple.example/login")]
    public void LinkTextShowingAHostThatCannotBeConverted_AddsTheRealSite(string text) =>
        Assert.EndsWith("（evil.example）", HtmlToMarkdown.Convert($"<a href=\"https://evil.example/\">{text}</a>").PlainText);

    [Theory]
    [InlineData("看 https://a.example/x(1).)]}! 好", "https://a.example/x(1)")]
    [InlineData("（https://a.example/((x)))）", "https://a.example/((x))")]
    public void BareUrl_DropsPunctuationAndUnpairedBrackets(string text, string url) => Assert.Contains($"\">{url}</a>", Shown(text));

    // 插件一封信最多抓 256 KB。每多一段就整份重來一次的寫法，這些信要好幾秒到好幾分鐘，這段時間收不到別的通知
    [Theory]
    [InlineData("https://a.example/", ")")]
    [InlineData("https://a.example/", ".")]
    [InlineData("<ul>", "<p>a")]
    [InlineData("", "a</x>")]
    [InlineData("", "<textarea>")]
    [InlineData("", "<b>a</b>")]
    public void HugeMails_AreConvertedQuickly(string start, string repeated)
    {
        var html = start + string.Concat(Enumerable.Repeat(repeated, 256 * 1024 / repeated.Length));
        HtmlToMarkdown.Convert("<p>暖機</p>");
        var watch = Stopwatch.StartNew();

        HtmlToMarkdown.Convert(html);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    // 主程式只留前 20,000 字。在區塊之間停，連結才不會被截成一半，露出 [文字](網址 這種原始寫法
    [Fact]
    public void LongMail_StopsBetweenBlocks_UnderTheHostLimit()
    {
        var html = string.Concat(Enumerable.Range(0, 400).Select(i => $"<p><a href=\"https://t.example/{new string('x', 80)}/{i}\">第 {i} 段</a></p>"));

        var converted = HtmlToMarkdown.Convert(html);

        Assert.True(converted.IsTruncated);
        Assert.InRange(converted.Markdown.Length, HtmlToMarkdown.MaxMarkdownLength - 200, HtmlToMarkdown.MaxMarkdownLength);
        Assert.EndsWith(")", converted.Markdown);
        Assert.Contains("第 399 段", converted.PlainText);
        Assert.False(HtmlToMarkdown.Convert("<p>短</p>").IsTruncated);
    }

    [Fact]
    public void TooDeep_Throws()
    {
        Assert.Equal("P(x)", Shown(string.Concat(Enumerable.Repeat("<div>", HtmlToMarkdown.MaxDepth)) + "x"));
        Assert.Throws<FormatException>(() => HtmlToMarkdown.Convert(string.Concat(Enumerable.Repeat("<div>", HtmlToMarkdown.MaxDepth + 1)) + "x"));
    }

    [Fact]
    public void Headings() =>
        Assert.Equal("H(標<i>題</i>) H(三) P(內文)", Shown("<h2>標<i>題</i></h2><h3>三</h3><p>內文</p>"));

    [Fact]
    public void Lists_NestAndNumber()
    {
        Assert.Equal("3. 甲\n\n   - 乙\n4. 丙", HtmlToMarkdown.Convert("<ol start=\"3\"><li>甲<ul><li>乙</li></ul></li><li>丙</li></ol>").Markdown);
        Assert.Equal("OL3[P(甲) UL[P(乙)]|P(丙)]", Shown("<ol start=\"3\"><li>甲<ul><li>乙</li></ul></li><li>丙</li></ol>"));
        Assert.Equal("UL[P(甲) P(乙)|P(丙)]", Shown("<ul><li><p>甲</p><p>乙</p></li><li>丙</li></ul>"));
        Assert.Equal("OL1[P(甲)]", Shown("<ol start=\"x\"><li>甲</li><li> </li></ol>"));
    }

    [Fact]
    public void Blockquote() =>
        Assert.Equal("P(前) Q[P(甲) P(<b>乙</b>)] P(後)", Shown("前<blockquote><p>甲</p><p><b>乙</b></p></blockquote>後"));

    [Fact]
    public void Pre_BecomesCodeBlock() =>
        Assert.Equal("CODE(a  b\n  *c* ```)", Shown("<pre>\na  b\n  <b>*c*</b> ```\n</pre>"));

    [Fact]
    public void Hr_BecomesRule() =>
        Assert.Equal("P(甲) HR P(乙)", Shown("<p>甲</p><hr><p>乙</p>"));

    [Fact]
    public void DataTable_BecomesTable()
    {
        Assert.Equal("P(標題) T*[[項目][時間]][[維護 a|b][18:00 20:00]][[<b>全天</b>][]]", Shown("""
            <table><caption>標題</caption>
            <thead><tr><th>項目</th><th>時間</th></tr></thead>
            <tbody><tr><td>維護 a|b</td><td>18:00<br>20:00</td></tr>
            <tr><td colspan="2"><b>全天</b></td></tr>
            <tr><td> </td><td></td></tr></tbody></table>
            """));
    }

    [Fact]
    public void LayoutTables_AreFlattened()
    {
        Assert.Equal("T*[[甲][乙]][[丙][丁]]", Shown("<table><tr><td><table><tr><td>甲</td><td>乙</td></tr><tr><td>丙</td><td>丁</td></tr></table></td></tr></table>"));
        Assert.Equal("P(甲) P(乙)", Shown("<table><tr><td>甲</td></tr><tr><td>乙</td></tr></table>"));
        Assert.Equal("P(甲) P(乙)", Shown("<table><tr><td>甲</td><td>乙</td></tr></table>"));
        Assert.Equal("P(甲) P(乙) P(丙) P(丁)", Shown("<table role=\"Presentation\"><tr><td>甲</td><td>乙</td></tr><tr><td>丙</td><td>丁</td></tr></table>"));
        Assert.Equal("UL[P(甲)] P(乙) P(丙) P(丁)", Shown("<table><tr><td><ul><li>甲</li></ul></td><td>乙</td></tr><tr><td>丙</td><td>丁</td></tr></table>"));

        var wide = "<tr>" + string.Concat(Enumerable.Repeat("<td>欄</td>", 21)) + "</tr>";
        Assert.DoesNotContain("T", Shown($"<table>{wide}{wide}</table>"));
    }

    [Fact]
    public void UnclosedTags_KeepAllText() =>
        Assert.Equal("P(甲) P(乙) UL[P(丙)|P(丁)] T*[[戊][己]][[庚][辛]] P(壬)",
            Shown("<p>甲<p>乙<ul><li>丙<li>丁</ul><table><tr><td>戊<td>己<tr><td>庚<td>辛</table></div></span>壬"));

    [Fact]
    public void Empty_IsEmpty()
    {
        var converted = HtmlToMarkdown.Convert("<html><body> <p> </p><img src=\"x\"></body></html>");
        Assert.Equal(("", ""), (converted.Markdown, converted.PlainText));
    }

    // Gmail 轉寄的電子報：排版表格、藏起來的預覽文字、追蹤用的 1×1 圖片、包在連結裡的圖片
    [Fact]
    public void ForwardedNewsletter_ShowsTextAndLinks_NotTrackingAddresses()
    {
        const string html = """
            <div dir="ltr">哈哈<br><br><div class="gmail_quote"><div dir="ltr" class="gmail_attr">---------- 轉寄的郵件 ---------<br>
            寄件者： <strong class="gmail_sendername">購物網站</strong> <span>&lt;<a href="mailto:news@shop.example">news@shop.example</a>&gt;</span><br></div><br><br>
            <div style="display:none;max-height:0;overflow:hidden">預覽文字 &zwnj;&nbsp;&zwnj;</div>
            <table width="100%" cellpadding="0"><tr><td align="center"><table width="600">
            <tr><td><a href="https://t.shop.example/click/a"><img src="https://img.shop.example/logo.png" alt="購物網站"></a></td>
            <td align="right"><a href="https://t.shop.example/click/b">請使用 APP 開啟</a></td></tr>
            <tr><td colspan="2"><b>會員: 銅級</b> | 再 <b>6</b> 筆訂單升級</td></tr>
            <tr><td colspan="2"><table width="100%"><tr>
            <td><a href="https://t.shop.example/click/c"><img src="https://img.shop.example/c.jpg" alt="居家清潔"></a></td>
            <td><a href="https://t.shop.example/click/d"><img src="https://img.shop.example/d.jpg" alt="健身好物"></a></td>
            </tr></table></td></tr>
            </table></td></tr></table>
            <img src="https://t.shop.example/open.gif" width="1" height="1" alt="">
            </div></div>
            """;

        Assert.Equal(
            "P(哈哈) P(---------- 轉寄的郵件 ---------<br>寄件者： <b>購物網站</b> <news@shop.example>) "
            + "P(<a href=\"https://t.shop.example/click/a\">購物網站</a>) P(<a href=\"https://t.shop.example/click/b\">請使用 APP 開啟</a>) "
            + "P(<b>會員: 銅級</b> | 再 <b>6</b> 筆訂單升級) "
            + "P(<a href=\"https://t.shop.example/click/c\">居家清潔</a>) P(<a href=\"https://t.shop.example/click/d\">健身好物</a>)",
            Shown(html));
        Assert.DoesNotContain("https://", HtmlToMarkdown.Convert(html).PlainText);
    }
}
